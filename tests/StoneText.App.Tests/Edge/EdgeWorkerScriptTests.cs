using System.Diagnostics;
using System.Text;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// The production Edge worker script driven by the pinned embeddable interpreter: its MP3
/// frame walk accepts a complete stream with a valid trailing ID3v1 tag and rejects a
/// truncated, discontinuous, or garbage-tailed stream as a synthesis failure.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class EdgeWorkerScriptTests
{
    [Fact]
    public void Measure_mp3_rejects_truncated_and_discontinuous_streams_and_accepts_id3v1() =>
        RunDriver();

    private static void RunDriver()
    {
        (string python, _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-measure-mp3");
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "edge", "worker.py"),
            Path.Combine(caseDirectory, "worker.py"));
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "shared", "protocol.py"),
            Path.Combine(caseDirectory, "protocol.py"));
        string driverPath = Path.Combine(caseDirectory, "driver.py");
        File.WriteAllText(driverPath, Driver, new UTF8Encoding(false));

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

    private const string Driver = """
        import importlib.util
        import os
        import tempfile

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("edge_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        worker.self_check()

        header = bytes([0xFF, 0xF3, 0xA4, 0xC0])
        frame = header + b"\x00" * (72 * 96 // 24 - 4)
        valid = frame * 3

        def measure(data):
            fd, path = tempfile.mkstemp(suffix=".mp3")
            try:
                with os.fdopen(fd, "wb") as handle:
                    handle.write(data)
                return worker.measure_mp3(path)
            finally:
                os.remove(path)

        def expect_truncated(data):
            try:
                measure(data)
            except worker.OperationFailure as failure:
                assert failure.category == "synthesis", failure.category
                assert failure.reason == "truncated MP3 stream", failure.reason
            else:
                raise AssertionError("a truncated or discontinuous stream must be rejected")

        frames, duration = measure(valid)
        assert frames == 3, frames
        assert abs(duration - 3 * 576 / 24000) < 1e-9, duration

        frames, duration = measure(valid + b"TAG" + b"\x00" * 125)
        assert frames == 3, frames
        assert abs(duration - 3 * 576 / 24000) < 1e-9, duration

        expect_truncated(valid + header + b"\x00" * 10)
        expect_truncated(frame * 2 + b"not a frame" + frame)
        expect_truncated(valid + b"X" * 128)
        expect_truncated(valid + b"garbage")
        print("ok")
        """;
}
