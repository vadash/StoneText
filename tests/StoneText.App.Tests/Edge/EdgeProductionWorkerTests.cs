using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// The production workers/edge/worker.py running in the staged embeddable runtime with the
/// vendored, patched edge-tts tree — offline-safe. Proves the pinned 96 kbps output-format
/// patch resolves in the vendored tree and that a forced outage surfaces as a typed
/// ProviderUnavailable with no committed output. Live-service proof belongs to the smoke slice.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class EdgeProductionWorkerTests
{
    [Fact]
    public void Staged_edge_runtime_pins_the_96kbps_output_format()
    {
        (string python, _, _) = EdgeRuntimeFixture.EnsureStaged();
        const string probe = """
            import inspect, json
            import edge_tts
            import edge_tts.communicate as communicate
            import edge_tts.constants as constants
            print(json.dumps({
                "bitrate": constants.MP3_BITRATE_BPS,
                "format": "audio-24khz-96kbitrate-mono-mp3" in inspect.getsource(communicate),
            }))
            """;
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-probe");
        string probeFile = Path.Combine(caseDirectory, "probe.py");
        File.WriteAllText(probeFile, probe, new UTF8Encoding(false));

        (string stdout, int exitCode) = RunCaptured(python, $"-I -X utf8 \"{probeFile}\"", caseDirectory);

        Assert.Equal(0, exitCode);
        var probeInfo = JsonSerializer.Deserialize<JsonElement>(stdout.Trim());
        Assert.Equal(96000, probeInfo.GetProperty("bitrate").GetInt32());
        Assert.True(probeInfo.GetProperty("format").GetBoolean(), "the vendored communicate module must carry the pinned 96 kbps format string");
    }

    [Fact]
    public void Offline_synthethize_surfaces_typed_provider_unavailable_and_discards_output()
    {
        (string python, string worker, _) = EdgeRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-production-offline");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        // The worker's test-only outage hooks point both service endpoints at an unroutable
        // local port: the offline ProviderUnavailable is deterministic with no network work.
        using var provider = new EdgeProvider(new EdgeProviderOptions
        {
            PythonExecutable = python,
            WorkerScript = worker,
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string>
            {
                ["TEMP"] = temp,
                ["TMP"] = temp,
                ["STONETEXT_EDGE_WSS_URL"] = "wss://127.0.0.1:9/edge/v1",
                ["STONETEXT_EDGE_VOICE_LIST"] = "https://127.0.0.1:9/voices/list",
            },
            ConfiguredConcurrency = 5,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(3),
        });
        string destination = Path.Combine(caseDirectory, "chunk.mp3");
        var request = new TtsSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", destination);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        // The native reason is preserved without leaking a package traceback as the contract.
        Assert.DoesNotContain("Traceback", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public void Production_worker_normalizes_script_subtag_voice_names_for_edge_tts()
    {
        (string python, string worker, _) = EdgeRuntimeFixture.EnsureStaged();
        string scripts = Path.GetDirectoryName(worker)!;
        // The probe imports the staged production module and lets the vendored package
        // construct a request for each mapped name; Communicate validates the voice without
        // contacting the service, so the proof needs no network.
        const string probe = """
            import json, sys
            sys.path.insert(0, sys.argv[1])
            import edge_tts
            import worker
            names = [
                "iu-Cans-CA-SiqiniqNeural",
                "iu-Cans-CA-TaqqiqNeural",
                "iu-Latn-CA-SiqiniqNeural",
                "iu-Latn-CA-TaqqiqNeural",
            ]
            mapped = {name: worker.normalize_voice_name(name) for name in names}
            accepted = {}
            for name, full in mapped.items():
                try:
                    edge_tts.Communicate("probe", full)
                    accepted[name] = True
                except Exception:
                    accepted[name] = False
            print(json.dumps({
                "siqiniq": mapped["iu-Cans-CA-SiqiniqNeural"],
                "accepted": accepted,
                "unchanged": worker.normalize_voice_name("en-US-AriaNeural"),
            }))
            """;
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-voice-normalize");
        string probeFile = Path.Combine(caseDirectory, "probe.py");
        File.WriteAllText(probeFile, probe, new UTF8Encoding(false));

        (string stdout, int exitCode) = RunCaptured(python, $"-I -X utf8 \"{probeFile}\" \"{scripts}\"", caseDirectory);

        Assert.Equal(0, exitCode);
        var probeInfo = JsonSerializer.Deserialize<JsonElement>(stdout.Trim());
        Assert.Equal(
            "Microsoft Server Speech Text to Speech Voice (iu-Cans-CA, SiqiniqNeural)",
            probeInfo.GetProperty("siqiniq").GetString());
        foreach (string name in new[]
        {
            "iu-Cans-CA-SiqiniqNeural",
            "iu-Cans-CA-TaqqiqNeural",
            "iu-Latn-CA-SiqiniqNeural",
            "iu-Latn-CA-TaqqiqNeural",
        })
            Assert.True(probeInfo.GetProperty("accepted").GetProperty(name).GetBoolean(), $"{name} must be accepted by edge-tts");
        Assert.Equal("en-US-AriaNeural", probeInfo.GetProperty("unchanged").GetString());
    }

    private static (string StdOut, int ExitCode) RunCaptured(string executable, string arguments, string workingDirectory)
    {
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            executable,
            arguments,
            workingDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>()),
            ChildLaunchAttributes.Normal,
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            job.Assign(child.ProcessHandle);
            resume.Resume();
            using var stdout = new StreamReader(
                new FileStream(new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            string stdoutText = stdout.ReadToEnd();
            Assert.True(child.WaitForExit(60_000), "the probe process must finish within 60s");
            return (stdoutText, child.ExitCode);
        }
    }
}
