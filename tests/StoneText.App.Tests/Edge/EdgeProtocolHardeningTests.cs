using System.Text.Json;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// The Edge adapter's translation of the shared protocol machine's neutral stops, proven once
/// in-process against the scripted transport: a malformed response, a wrong protocol version,
/// stdout EOF before the handshake, and a worker exit after the handshake each surface as a
/// typed transport failure kind on the Edge client itself — never a TTS failure category, never
/// completion. The live fixture modes are proven over real IPC in EdgeFailureMappingTests and
/// EdgeProductionWorkerTests. No test here spawns a process.
/// </summary>
public sealed class EdgeProtocolHardeningTests
{
    public static TheoryData<string, TtsFailureKind, bool, string> HardeningModes => new()
    {
        // Mode, expected transport failure kind, whether the run must terminate the worker, and
        // the exact fragment of the rendered failure message.
        { "malformed", TtsFailureKind.MalformedResponse, false, "Malformed Edge worker response: 'not-json'." },
        { "wrong-version", TtsFailureKind.VersionMismatch, true, "worker speaks 99, application expects 1" },
        { "eof", TtsFailureKind.PrematureEof, false, "handshake failed: stdout closed before the started event (exit code 0)" },
        { "exit-after-start", TtsFailureKind.PrematureEof, false, "closed stdout before completing (exit code 3)" },
    };

    [Theory]
    [MemberData(nameof(HardeningModes))]
    public void Hardening_mode_surfaces_as_a_typed_transport_failure_kind(
        string mode, TtsFailureKind kind, bool terminatesWorker, string messageFragment)
    {
        var transport = new ScriptedWorkerTransport();
        Script(transport, mode);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => new EdgeWorkerClient(transport).Run(Options(mode), CancellationToken.None));

        Assert.Equal(kind, failure.Kind);
        Assert.Contains(messageFragment, failure.Message, StringComparison.Ordinal);
        // A transport-side failure kind is orthogonal to the five TTS failure categories: the
        // worker never reported a provider-domain outcome, so no category may appear.
        Assert.Null(failure.Category);
        Assert.Equal(terminatesWorker, transport.JobTerminated);
    }

    private static EdgeWorkerRunOptions Options(string label)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"edge-hardening-{label}");
        return new EdgeWorkerRunOptions
        {
            PythonExecutable = "python",
            WorkerScript = "worker.py",
            WorkingDirectory = caseDirectory,
            RequestLine = EdgeProtocol.CatalogRequest("corr-hardening"),
            CorrelationId = "corr-hardening",
            HandshakeTimeout = TimeSpan.FromSeconds(5),
            TotalTimeout = TimeSpan.FromSeconds(30),
            ExitTimeout = TimeSpan.FromSeconds(5),
            CancelGracePeriod = TimeSpan.FromSeconds(5),
        };
    }

    private static void Script(ScriptedWorkerTransport transport, string mode)
    {
        transport.OnStart = child =>
        {
            switch (mode)
            {
                case "malformed":
                    child.Stdout.Enqueue(Line(1, null, "started"));
                    child.Stdout.Enqueue("not-json");
                    break;
                case "wrong-version":
                    child.Stdout.Enqueue(Line(99, null, "started"));
                    break;
                case "eof":
                    child.Exit(0);
                    break;
                case "exit-after-start":
                    child.Stdout.Enqueue(Line(1, null, "started"));
                    child.Exit(3);
                    break;
            }
        };
    }

    private static string Line(int protocol, string? id, string @event) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = protocol,
            ["id"] = id,
            ["event"] = @event,
        });
}
