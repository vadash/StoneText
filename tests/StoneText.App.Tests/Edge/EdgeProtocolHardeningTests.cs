using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Protocol hardening against real fixture workers: a malformed line, a wrong protocol
/// version, a premature EOF, and an exit right after the handshake are all typed visible
/// failures that can never read as completion (mirrors the BookNLP IPC tests).
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeProtocolHardeningTests
{
    private static EdgeWorkerRunOptions Options(string mode)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory($"edge-protocol-{mode}");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        return new EdgeWorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "edge_fixture_worker.py"),
            WorkerArguments = $"--mode {mode}",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            RequestLine = EdgeProtocol.CatalogRequest($"corr-{mode}"),
            CorrelationId = $"corr-{mode}",
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
            ExitTimeout = TimeSpan.FromSeconds(30),
            CancelGracePeriod = TimeSpan.FromSeconds(20),
        };
    }

    [Fact]
    public void Malformed_response_is_a_visible_failure()
    {
        using var job = JobObject.CreateKillOnClose();
        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => new EdgeWorkerClient(job).Run(Options("malformed"), CancellationToken.None));

        Assert.Equal(EdgeFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains("this is not json at all", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Protocol_version_mismatch_is_a_visible_failure()
    {
        using var job = JobObject.CreateKillOnClose();
        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => new EdgeWorkerClient(job).Run(Options("wrong-version"), CancellationToken.None));

        Assert.Equal(EdgeFailureKind.VersionMismatch, failure.Kind);
        Assert.Contains("version mismatch", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("99", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Premature_eof_without_any_event_is_a_visible_failure()
    {
        using var job = JobObject.CreateKillOnClose();
        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => new EdgeWorkerClient(job).Run(Options("eof"), CancellationToken.None));

        Assert.Equal(EdgeFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("stdout closed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Worker_exit_after_handshake_is_a_visible_failure()
    {
        using var job = JobObject.CreateKillOnClose();
        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => new EdgeWorkerClient(job).Run(Options("exit-after-start"), CancellationToken.None));

        Assert.Equal(EdgeFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("exit code 3", failure.Message, StringComparison.Ordinal);
    }
}
