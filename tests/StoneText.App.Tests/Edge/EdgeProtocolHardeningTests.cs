using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// EdgeWorkerClient owns its response parser, so a malformed line must surface as a typed
/// visible failure on the Edge client itself. The remaining failure modes (version mismatch,
/// premature EOF, exit after handshake) share the worker-loop shape already proven typed on
/// BookNlpWorkerClient in WorkerIpcTests and are not mirrored here.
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
    }
}
