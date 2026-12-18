using System.Text.Json;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.WorkerClient;
using Xunit;

namespace StoneText.App.Tests.WorkerClient;

/// <summary>
/// The resident worker client driven through the scripted transport: one worker process serves
/// sequential sends, a dead worker is replaced in the same caller-owned job, a worker error event
/// ends its round without killing the worker, and every process-level stop (mismatched done,
/// deadline, cancellation, missing result file) terminates the process so the next send starts a
/// fresh one. No test here spawns a process.
/// </summary>
public sealed class ResidentWorkerClientTests
{
    private const int Protocol = 1;

    private sealed record TestLaunchOptions : WorkerLaunchOptions;

    private static ResidentWorkerClient Client(ScriptedWorkerTransport transport, TimeSpan? totalTimeout = null) =>
        new(
            transport,
            new TestLaunchOptions
            {
                PythonExecutable = "python",
                WorkerScript = "worker.py",
                WorkingDirectory = WorkPaths.NewCaseDirectory("resident-worker"),
            },
            Protocol,
            TimeSpan.FromSeconds(5),
            totalTimeout ?? TimeSpan.FromSeconds(30));

    private static string Line(int protocol, string? id, string @event, string? message = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = protocol,
            ["id"] = id,
            ["event"] = @event,
            ["message"] = message,
        });

    private static string Request(string id) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = Protocol,
            ["id"] = id,
            ["op"] = "synthesize",
        });

    private static string CancelLine(string id) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = Protocol,
            ["id"] = id,
            ["op"] = "cancel",
        });

    private static bool IsCancelOf(string line, string id)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.TryGetProperty("op", out JsonElement op)
            && op.GetString() == "cancel"
            && document.RootElement.GetProperty("id").GetString() == id;
    }

    private static string? IdOf(string requestLine) =>
        JsonDocument.Parse(requestLine).RootElement.GetProperty("id").GetString();

    private static void ScriptStarted(ScriptedWorkerTransport transport, Action<ScriptedWorkerChild, string> onRequest)
    {
        transport.OnStart = child =>
        {
            child.OnStdinLine = request => onRequest(child, request);
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
        };
    }

    [Fact]
    public void Two_sequential_sends_reuse_one_worker_process()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request => child.Stdout.Enqueue(Line(Protocol, IdOf(request), "done"));
        };
        using var client = Client(transport);

        WorkerClientDone first = client.Send(Request("chunk-1"), "chunk-1", null, CancellationToken.None);
        WorkerClientDone second = client.Send(Request("chunk-2"), "chunk-2", null, CancellationToken.None);

        Assert.Equal(1, starts);
        Assert.Equal("chunk-1", first.CorrelationId);
        Assert.Equal("chunk-2", second.CorrelationId);
        Assert.Equal(4242, client.CurrentProcessId);
        Assert.False(transport.JobTerminated);
        Assert.False(transport.Child!.HasExited);
    }

    [Fact]
    public void A_send_after_the_worker_exits_spawns_a_fresh_child_in_the_same_job()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            int generation = starts;
            child.OnStdinLine = request =>
            {
                child.Stdout.Enqueue(Line(Protocol, IdOf(request), "done"));
                if (generation == 1)
                    child.Exit(0);
            };
        };
        using var client = Client(transport);

        client.Send(Request("first"), "first", null, CancellationToken.None);
        WorkerClientDone second = client.Send(Request("second"), "second", null, CancellationToken.None);

        Assert.Equal(2, starts);
        Assert.Equal("second", second.CorrelationId);
        Assert.False(transport.JobTerminated);
    }

    [Fact]
    public void Done_with_a_mismatched_correlation_id_stops_the_round()
    {
        var transport = new ScriptedWorkerTransport();
        ScriptStarted(transport, (child, _) => child.Stdout.Enqueue(Line(Protocol, "other", "done")));
        using var client = Client(transport);

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("chunk"), "chunk", null, CancellationToken.None));

        Assert.Equal(WorkerStopReason.CorrelationMismatch, stop.Reason);
        Assert.Equal("other", stop.DoneCorrelationId);
    }

    [Fact]
    public void A_malformed_response_line_ends_the_worker_so_the_next_send_respawns()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            int generation = starts;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                if (generation == 1)
                    child.Stdout.Enqueue("not a protocol event");
                else
                    child.Stdout.Enqueue(Line(Protocol, IdOf(request), "done"));
            };
        };
        using var client = Client(transport);

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("garbled"), "garbled", null, CancellationToken.None));
        WorkerClientDone next = client.Send(Request("next"), "next", null, CancellationToken.None);

        Assert.Equal(WorkerStopReason.MalformedLine, stop.Reason);
        Assert.Equal(2, starts);
        Assert.Equal("next", next.CorrelationId);
    }

    [Fact]
    public void A_worker_error_event_surfaces_its_line_and_the_worker_keeps_serving()
    {
        var transport = new ScriptedWorkerTransport();
        string? errorLine = null;
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                string id = IdOf(request)!;
                if (id == "broken")
                {
                    errorLine = Line(Protocol, id, "error", message: "synthesis exploded");
                    child.Stdout.Enqueue(errorLine);
                }
                else
                {
                    child.Stdout.Enqueue(Line(Protocol, id, "done"));
                }
            };
        };
        using var client = Client(transport);

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("broken"), "broken", null, CancellationToken.None));
        ScriptedWorkerChild worker = transport.Child!;
        WorkerClientDone next = client.Send(Request("next"), "next", null, CancellationToken.None);

        Assert.Equal(WorkerStopReason.WorkerErrorEvent, stop.Reason);
        Assert.Equal(errorLine, stop.RawEventLine);
        Assert.Equal("next", next.CorrelationId);
        Assert.Equal(1, starts);
        Assert.Same(worker, transport.Child);
        Assert.False(transport.JobTerminated);
    }

    [Fact]
    public void Cancellation_terminates_the_worker_discards_the_committed_file_and_a_later_send_spawns()
    {
        var transport = new ScriptedWorkerTransport();
        string resultFile = Path.Combine(WorkPaths.NewCaseDirectory("resident-cancel"), "chunk.wav");
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            int generation = starts;
            child.OnStdinLine = request =>
            {
                if (generation == 1)
                    File.WriteAllText(resultFile, "a raced commit the cancel must discard");
                else
                    child.Stdout.Enqueue(Line(Protocol, IdOf(request), "done"));
            };
        };
        using var client = Client(transport);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("slow"), "slow", resultFile, cancellation.Token));
        WorkerClientDone next = client.Send(Request("next"), "next", null, CancellationToken.None);

        Assert.Equal(WorkerStopReason.ClientCancel, stop.Reason);
        Assert.True(transport.JobTerminated, "a cancelled worker must not outlive the round");
        Assert.False(File.Exists(resultFile));
        Assert.Equal(2, starts);
        Assert.Equal("next", next.CorrelationId);
    }

    [Fact]
    public void Exceeding_the_total_deadline_terminates_the_worker()
    {
        var transport = new ScriptedWorkerTransport();
        ScriptStarted(transport, (_, _) => { });
        using var client = Client(transport, TimeSpan.FromMilliseconds(300));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("never"), "never", null, CancellationToken.None));

        Assert.Equal(WorkerStopReason.TotalTimeoutExceeded, stop.Reason);
        Assert.Equal(TimeSpan.FromMilliseconds(300), stop.TimeBudget);
        Assert.True(transport.JobTerminated);
    }

    [Fact]
    public void Exceeding_the_total_deadline_discards_a_committed_result_file()
    {
        string resultFile = Path.Combine(WorkPaths.NewCaseDirectory("resident-timeout"), "chunk.wav");
        var transport = new ScriptedWorkerTransport();
        ScriptStarted(
            transport,
            (_, _) => File.WriteAllText(resultFile, "a raced commit the timeout must discard"));
        using var client = Client(transport, TimeSpan.FromMilliseconds(300));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("never"), "never", resultFile, CancellationToken.None));

        Assert.Equal(WorkerStopReason.TotalTimeoutExceeded, stop.Reason);
        Assert.True(transport.JobTerminated);
        Assert.False(File.Exists(resultFile));
    }

    [Fact]
    public void Cooperative_cancel_keeps_the_worker_session_and_the_next_send_reuses_it()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        string? cancelLine = null;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                if (IsCancelOf(request, "slow"))
                {
                    cancelLine = request;
                    child.Stdout.Enqueue(Line(Protocol, "slow", "progress"));
                    child.Stdout.Enqueue(Line(Protocol, "slow", "cancelled"));
                    return;
                }
                string id = IdOf(request)!;
                if (id == "slow")
                    return;
                child.Stdout.Enqueue(Line(Protocol, id, "done"));
            };
        };
        using var client = Client(transport);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(
                Request("slow"),
                "slow",
                null,
                cancellation.Token,
                CancelLine("slow"),
                TimeSpan.FromSeconds(2)));
        ScriptedWorkerChild worker = transport.Child!;
        WorkerClientDone next = client.Send(Request("next"), "next", null, CancellationToken.None);

        Assert.Equal(WorkerStopReason.ClientCancel, stop.Reason);
        Assert.NotNull(cancelLine);
        Assert.Equal("next", next.CorrelationId);
        Assert.Equal(1, starts);
        Assert.Same(worker, transport.Child);
        Assert.Equal(4242, client.CurrentProcessId);
        Assert.False(transport.JobTerminated);
        Assert.False(worker.HasExited);
    }

    [Fact]
    public void Cooperative_cancel_discards_a_raced_committed_result_and_keeps_the_worker()
    {
        var transport = new ScriptedWorkerTransport();
        string resultFile = Path.Combine(WorkPaths.NewCaseDirectory("resident-coop-race"), "chunk.wav");
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                if (IsCancelOf(request, "slow"))
                {
                    File.WriteAllText(resultFile, "a raced commit the cancel must discard");
                    child.Stdout.Enqueue(Line(Protocol, "slow", "done"));
                    return;
                }
                string id = IdOf(request)!;
                if (id == "slow")
                    return;
                child.Stdout.Enqueue(Line(Protocol, id, "done"));
            };
        };
        using var client = Client(transport);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(
                Request("slow"),
                "slow",
                resultFile,
                cancellation.Token,
                CancelLine("slow"),
                TimeSpan.FromSeconds(2)));

        Assert.Equal(WorkerStopReason.ClientCancel, stop.Reason);
        Assert.False(File.Exists(resultFile));
        Assert.Equal(1, starts);
        Assert.False(transport.JobTerminated);
        Assert.False(transport.Child!.HasExited);
        Assert.Equal(4242, client.CurrentProcessId);
    }

    [Fact]
    public void Cooperative_cancel_timeout_hard_kills_the_worker_and_clears_the_session()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                string id = IdOf(request)!;
                if (id == "slow")
                    return;
                child.Stdout.Enqueue(Line(Protocol, id, "done"));
            };
        };
        using var client = Client(transport);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(
                Request("slow"),
                "slow",
                null,
                cancellation.Token,
                CancelLine("slow"),
                TimeSpan.FromMilliseconds(150)));
        WorkerClientDone next = client.Send(Request("next"), "next", null, CancellationToken.None);

        Assert.Equal(WorkerStopReason.ClientCancel, stop.Reason);
        Assert.True(transport.JobTerminated);
        Assert.Equal(2, starts);
        Assert.Equal("next", next.CorrelationId);
    }

    [Fact]
    public void Cooperative_cancel_rejects_an_unmatched_cancelled_response_and_stops_the_session()
    {
        var transport = new ScriptedWorkerTransport();
        int starts = 0;
        transport.OnStart = child =>
        {
            starts++;
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                if (IsCancelOf(request, "slow"))
                {
                    child.Stdout.Enqueue(Line(Protocol, "other", "cancelled"));
                    return;
                }
                string id = IdOf(request)!;
                if (id == "slow")
                    return;
                child.Stdout.Enqueue(Line(Protocol, id, "done"));
            };
        };
        using var client = Client(transport);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(
                Request("slow"),
                "slow",
                null,
                cancellation.Token,
                CancelLine("slow"),
                TimeSpan.FromSeconds(2)));

        Assert.Equal(WorkerStopReason.ClientCancel, stop.Reason);
        Assert.True(transport.JobTerminated);
        Assert.True(transport.Child!.HasExited);
        Assert.Equal(0, client.CurrentProcessId);
        Assert.Equal(1, starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Done_without_a_usable_committed_result_file_stops_the_round(bool createEmpty)
    {
        string resultFile = Path.Combine(WorkPaths.NewCaseDirectory("resident-missing"), "chunk.wav");
        if (createEmpty)
            File.WriteAllBytes(resultFile, []);
        var transport = new ScriptedWorkerTransport();
        ScriptStarted(transport, (child, request) => child.Stdout.Enqueue(Line(Protocol, IdOf(request), "done")));
        using var client = Client(transport);

        WorkerClientStopException stop = Assert.Throws<WorkerClientStopException>(
            () => client.Send(Request("chunk"), "chunk", resultFile, CancellationToken.None));

        Assert.Equal(WorkerStopReason.MissingResultFile, stop.Reason);
        Assert.Equal(resultFile, stop.Detail);
        Assert.True(transport.Child!.HasExited, "the worker must not outlive a stop");
    }
}
