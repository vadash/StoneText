using System.Diagnostics;
using System.Text;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The production OmniVoice worker script driven by the pinned embeddable interpreter: its WAV
/// writer stages beside the destination and replaces it atomically, and its runtime passes the
/// manifest-pinned revision from the child environment to the model loader.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class OmniVoiceWorkerScriptTests
{
    [Fact]
    public void Write_wav_stages_beside_the_destination_and_replaces_it_atomically()
    {
        RunDriver("omnivoice-write-wav", WriteWavDriver);
    }

    [Fact]
    public void Runtime_passes_the_manifest_pinned_revision_to_the_model_loader()
    {
        RunDriver("omnivoice-revision", RevisionDriver);
    }

    private static void RunDriver(string caseName, string driver)
    {
        (string python, _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory(caseName);
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "worker.py"),
            Path.Combine(caseDirectory, "worker.py"));
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "shared", "protocol.py"),
            Path.Combine(caseDirectory, "protocol.py"));
        string driverPath = Path.Combine(caseDirectory, "driver.py");
        File.WriteAllText(driverPath, driver, new UTF8Encoding(false));

        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = caseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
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
    }

    private const string WriteWavDriver = """
        import importlib.util
        import os
        import wave

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        out_dir = os.path.join(root, "out")
        os.makedirs(out_dir, exist_ok=True)
        dest = os.path.join(out_dir, "chunk.wav")
        sentinel = b"previous complete file"
        with open(dest, "wb") as handle:
            handle.write(sentinel)

        real_replace = os.replace

        def fail_replace(source, target):
            raise OSError("simulated replace failure")

        worker.os.replace = fail_replace
        try:
            worker.write_wav(dest, b"\x00\x00" * 240)
        except OSError:
            pass
        else:
            raise AssertionError("write_wav must propagate a failed replace")
        worker.os.replace = real_replace
        with open(dest, "rb") as handle:
            assert handle.read() == sentinel, "a failed write replaced the previous destination"
        assert not [name for name in os.listdir(out_dir) if ".part" in name], "a failed write left a partial file"

        pcm = b"\x01\x00" * 2400
        frames, framerate = worker.write_wav(dest, pcm)
        assert (frames, framerate) == (2400, 24000), (frames, framerate)
        with wave.open(dest, "rb") as source:
            assert source.getnchannels() == 1
            assert source.getsampwidth() == 2
            assert source.getframerate() == 24000
            assert source.getnframes() == 2400
        assert not [name for name in os.listdir(out_dir) if ".part" in name], "a successful write left a partial file"
        print("ok")
        """;

    private const string RevisionDriver = """
        import importlib.util
        import os
        import sys
        import types

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        calls = []

        class FakeModel:
            @staticmethod
            def from_pretrained(*args, **kwargs):
                calls.append((args, kwargs))
                return object()

        torch = types.ModuleType("torch")
        torch.__version__ = "2.0.0+cu128"
        torch.float16 = "float16"
        torch.cuda = types.SimpleNamespace(
            is_available=lambda: True,
            get_device_properties=lambda index: types.SimpleNamespace(total_memory=1024 * 1024 * 1024),
            get_device_name=lambda index: "Fake GPU",
            get_device_capability=lambda index: (7, 5),
            reset_peak_memory_stats=lambda: None,
        )
        torchaudio = types.ModuleType("torchaudio")
        torchaudio.__version__ = "2.0.0"
        numpy = types.ModuleType("numpy")
        omnivoice = types.ModuleType("omnivoice")
        omnivoice.OmniVoice = FakeModel
        sys.modules["torch"] = torch
        sys.modules["torchaudio"] = torchaudio
        sys.modules["numpy"] = numpy
        sys.modules["omnivoice"] = omnivoice

        revision = "c5fdb5ccb189668d56333f77ba2629f4cd7535f4"
        os.environ["STONETEXT_OMNIVOICE_REVISION"] = revision
        worker.runtime()
        assert len(calls) == 1
        args, kwargs = calls[0]
        assert args[0] == worker.MODEL_ID, args
        assert kwargs.get("revision") == revision, kwargs

        worker._runtime = None
        os.environ.pop("STONETEXT_OMNIVOICE_REVISION")
        worker.runtime()
        args, kwargs = calls[1]
        assert "revision" not in kwargs, kwargs
        print("ok")
        """;
}
