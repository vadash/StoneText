using System.Diagnostics;
using System.Text;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The production STT worker script driven by the pinned embeddable interpreter with a stubbed
/// faster-whisper: the <c>transcribe_only</c> handler returns transcript text and duration,
/// never imports or loads pyannote, and builds the Whisper model once across requests.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class SttWorkerScriptTests
{
    [Fact]
    public void Transcribe_only_reuses_one_whisper_model_without_diarization() =>
        RunDriver();

    private static void RunDriver()
    {
        (string python, _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-transcribe-only-script");
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "stt", "worker.py"),
            Path.Combine(caseDirectory, "worker.py"));
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "shared", "protocol.py"),
            Path.Combine(caseDirectory, "protocol.py"));
        string driverPath = Path.Combine(caseDirectory, "driver.py");
        File.WriteAllText(driverPath, Driver, new UTF8Encoding(false));

        var start = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = caseDirectory,
        };
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(driverPath);
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), "the worker script probe timed out");
        string stdout = output.GetAwaiter().GetResult();
        string stderr = error.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"worker script probe failed: {stdout} {stderr}");
        Assert.Contains("transcribe_only ok", stdout, StringComparison.Ordinal);
    }

    private const string Driver = """
        import sys
        import types

        loads = []

        class Word:
            def __init__(self, word, start, end):
                self.word = word
                self.start = start
                self.end = end

        class Segment:
            words = [Word(" Hello,", 0.0, 0.4), Word(" world.", 0.4, 0.9)]

        class WhisperModel:
            def __init__(self, name, device=None, compute_type=None):
                loads.append(name)

            def transcribe(self, path, language=None, word_timestamps=None):
                return [Segment()], {}

        class BatchedInferencePipeline:
            def __init__(self, model):
                self.model = model

            def transcribe(self, path, language=None, batch_size=None, word_timestamps=None):
                return [Segment()], {}

        stub = types.ModuleType("faster_whisper")
        stub.WhisperModel = WhisperModel
        stub.BatchedInferencePipeline = BatchedInferencePipeline
        sys.modules["faster_whisper"] = stub

        import importlib.util
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("stt_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        worker.read_audio_duration = lambda path: 2.5

        assert "transcribe_only" in worker.OPS


        class Stream:
            def __init__(self):
                self.sent = []

            def send(self, event, correlation_id, **fields):
                self.sent.append((event, correlation_id, fields))


        stream = Stream()
        for correlation_id in ("one", "two"):
            worker.transcribe_only_request(
                stream,
                {"id": correlation_id, "op": "transcribe_only", "audio": "chunk.wav"},
            )

        assert len(loads) == 1, "Whisper model built %d times across requests" % len(loads)
        assert not any(name.startswith("pyannote") for name in sys.modules), "pyannote was imported"
        for event, correlation_id, fields in stream.sent:
            assert event == "done", event
            assert fields["transcript"] == "Hello, world.", fields
            assert fields["duration_seconds"] == 2.5, fields
            assert fields["device"] in ("cpu", "cuda"), fields
            assert all("speaker" not in word for word in fields["words"]), fields
        print("transcribe_only ok: one model load, no diarization")
        """;
}
