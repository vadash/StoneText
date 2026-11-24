using System.Diagnostics;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.WorkerClient;

/// <summary>
/// The worker-client protocol machine proven once against the scripted transport, through the
/// real BookNlpWorkerClient entry point: a good run commits its result after the worker exits,
/// each run carries a fresh correlation id, and every abnormal path — malformed response,
/// version mismatch, mismatched done correlation, premature EOF, bad exit after the handshake,
/// refused spawn — surfaces as a typed visible failure that is never completion. Cancellation
/// waits the grace window for a graceful worker answer, terminates an unresponsive worker, and
/// discards whatever the worker committed in a race; progress rides through to the callback and
/// drained stderr surfaces inside failure messages. No test here spawns a process.
/// </summary>
public sealed class WorkerClientScriptedTests
{
    private static WorkerRunOptions Options(ScriptedWorkerTransport transport, string label)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"worker-client-{label}");
        return new WorkerRunOptions
        {
            PythonExecutable = "python",
            WorkerScript = "worker.py",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string>(),
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            HandshakeTimeout = TimeSpan.FromSeconds(5),
            TotalTimeout = TimeSpan.FromSeconds(30),
            ExitTimeout = TimeSpan.FromSeconds(5),
            CancelGracePeriod = TimeSpan.FromSeconds(5),
        };
    }

    private static string Line(
        int protocol, string? id, string @event,
        string? message = null, string? result = null, int? percent = null, string? stage = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = protocol,
            ["id"] = id,
            ["event"] = @event,
            ["message"] = message,
            ["result"] = result,
            ["percent"] = percent,
            ["stage"] = stage,
        });

    private static string? CorrelationIdOf(string requestLine) =>
        JsonDocument.Parse(requestLine).RootElement.GetProperty("id").GetString();

    /// <summary>Scripts the started handshake, then lets the test react to the analyze request.</summary>
    private static void ScriptStarted(ScriptedWorkerTransport transport, Action<ScriptedWorkerChild, string>? onRequest = null)
    {
        transport.OnStart = child =>
        {
            child.OnStdinLine = request => onRequest?.Invoke(child, request);
            child.Stdout.Enqueue(Line(1, null, "started"));
        };
    }

    private static AnalysisFailedException Failure(Action run)
    {
        var caught = Assert.Throws<AnalysisFailedException>(run);
        Assert.True(caught.Message.Length > 0, "a visible failure must carry a message");
        return caught;
    }

    /// <summary>Commits the caller-owned result file the way a sane worker would, then reports done.</summary>
    private static void CommitAndReportDone(ScriptedWorkerChild child, WorkerRunOptions options, string request)
    {
        File.WriteAllText(options.ResultFile, "{}");
        child.Stdout.Enqueue(Line(1, CorrelationIdOf(request), "done", result: options.ResultFile), () => child.Exit(0));
    }

    [Fact]
    public void Ok_run_commits_result_after_worker_exit_and_reports_done()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "ok");
        ScriptStarted(transport, (child, request) => CommitAndReportDone(child, options, request));
        var client = new BookNlpWorkerClient(transport);

        WorkerRunOutcome outcome = client.Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        Assert.Equal(options.ResultFile, outcome.DoneEvent.Result);
        Assert.Equal(outcome.DoneEvent.Id, outcome.CorrelationId);
        Assert.Contains(outcome.CorrelationId, transport.WrittenLines[0]);
        Assert.Equal(4242, client.CurrentWorkerProcessId);
        Assert.True(File.Exists(options.ResultFile));
        Assert.True(transport.Child!.HasExited, "the worker must have exited before the run returns");
        Assert.False(transport.JobTerminated);
    }

    [Fact]
    public void Correlation_ids_are_distinct_per_run()
    {
        var firstTransport = new ScriptedWorkerTransport();
        WorkerRunOptions firstOptions = Options(firstTransport, "correlation-first");
        ScriptStarted(firstTransport, (child, request) => CommitAndReportDone(child, firstOptions, request));
        WorkerRunOutcome first = new BookNlpWorkerClient(firstTransport).Run(firstOptions, CancellationToken.None);

        var secondTransport = new ScriptedWorkerTransport();
        WorkerRunOptions secondOptions = Options(secondTransport, "correlation-second");
        ScriptStarted(secondTransport, (child, request) => CommitAndReportDone(child, secondOptions, request));
        WorkerRunOutcome second = new BookNlpWorkerClient(secondTransport).Run(secondOptions, CancellationToken.None);

        Assert.NotEqual(first.CorrelationId, second.CorrelationId);
        Assert.Contains(first.CorrelationId, firstTransport.WrittenLines[0]);
        Assert.Contains(second.CorrelationId, secondTransport.WrittenLines[0]);
    }

    [Fact]
    public void Malformed_response_is_a_visible_failure()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "malformed");
        ScriptStarted(transport, (child, _) => child.Stdout.Enqueue("not-json"));

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains("Malformed worker response: 'not-json'.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Protocol_version_mismatch_is_a_visible_failure()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "wrong-version");
        transport.OnStart = child => child.Stdout.Enqueue(Line(99, null, "started"));

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.VersionMismatch, failure.Kind);
        Assert.Contains("worker speaks 99", failure.Message, StringComparison.Ordinal);
        Assert.True(transport.JobTerminated, "a worker speaking the wrong protocol must not outlive the run");
    }

    [Theory]
    [InlineData("wrong-done-id", "other-id")]
    [InlineData("no-done-id", null)]
    public void Done_with_a_mismatched_correlation_id_is_a_typed_failure(string label, string? doneId)
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, label);
        ScriptStarted(transport, (child, _) => child.Stdout.Enqueue(Line(1, doneId, "done")));

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains($"done carried id '{doneId ?? "(none)"}' for request '", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Graceful_cancel_receives_the_cancelled_answer_without_terminating()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "graceful-cancel");
        using var cancellation = new CancellationTokenSource();
        transport.OnStart = child =>
        {
            child.Stdout.Enqueue(Line(1, null, "started"));
            child.OnStdinLine = line =>
            {
                using JsonDocument request = JsonDocument.Parse(line);
                string? operation = request.RootElement.GetProperty("op").GetString();
                if (operation == "analyze")
                    cancellation.Cancel();
                else if (operation == "cancel")
                    child.Stdout.Enqueue(Line(1, CorrelationIdOf(line), "cancelled"), () => child.Exit(0));
            };
        };
        var client = new BookNlpWorkerClient(transport);

        AnalysisFailedException failure = Failure(() => client.Run(options, cancellation.Token));

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.False(File.Exists(options.ResultFile));
        // The worker answered within the grace window and exited: no termination may occur.
        Assert.False(transport.JobTerminated);
        Assert.Equal(2, transport.WrittenLines.Count);
    }

    [Fact]
    public void Unresponsive_worker_is_terminated_after_the_cancel_grace_and_commits_no_late_result()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "unresponsive-cancel") with
        {
            CancelGracePeriod = TimeSpan.FromMilliseconds(300),
        };
        using var cancellation = new CancellationTokenSource();
        ScriptStarted(transport, (_, _) => cancellation.Cancel());
        File.WriteAllText(options.ResultFile, "a raced commit the cancel must discard");
        var client = new BookNlpWorkerClient(transport);

        AnalysisFailedException failure = Failure(() => client.Run(options, cancellation.Token));

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.True(transport.JobTerminated, "a worker silent through the grace window must be terminated");
        Assert.False(File.Exists(options.ResultFile), "a committed result may not survive a cancel");
        Assert.Equal(4242, client.CurrentWorkerProcessId);
    }

    [Fact]
    public void Premature_eof_before_the_handshake_is_a_visible_failure()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "eof");
        transport.OnStart = child => child.Exit(0);

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("stdout closed before the started event (exit code 0)", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Worker_exit_after_handshake_with_bad_exit_code_is_a_visible_failure()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "exit-after-start");
        ScriptStarted(transport, (child, _) => child.Exit(3));

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("Worker closed stdout before completing (exit code 3)", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Spawn_failure_reports_no_process_and_stays_typed()
    {
        var transport = new ScriptedWorkerTransport { SpawnError = "python.exe not found" };
        WorkerRunOptions options = Options(transport, "spawn-failure");
        var client = new BookNlpWorkerClient(transport);

        AnalysisFailedException failure = Failure(() => client.Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.SpawnFailed, failure.Kind);
        Assert.Equal("Could not start the BookNLP worker: python.exe not found", failure.Message);
        Assert.Equal(0, client.CurrentWorkerProcessId);
        Assert.Null(transport.Child);
    }

    [Fact]
    public void Repeated_spawn_failures_stay_typed()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var transport = new ScriptedWorkerTransport { SpawnError = "refused" };
            WorkerRunOptions options = Options(transport, "spawn-failure-repeat");
            var client = new BookNlpWorkerClient(transport);

            AnalysisFailedException failure = Failure(() => client.Run(options, CancellationToken.None));

            Assert.Equal(AnalysisFailureKind.SpawnFailed, failure.Kind);
            Assert.Equal(0, client.CurrentWorkerProcessId);
        }
    }

    [Fact]
    public void Job_assignment_failure_terminates_the_child_and_never_resumes_it()
    {
        var transport = new ScriptedWorkerTransport { AssignmentError = "access denied" };
        WorkerRunOptions options = Options(transport, "assign-failure");

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.JobAssignmentFailed, failure.Kind);
        Assert.Equal("Could not assign the BookNLP worker to its job: access denied", failure.Message);
        Assert.True(transport.Child!.Suspension.Released, "the suspension must be released on every path");
        Assert.False(transport.Child.Suspension.Resumed, "a child outside its job must never run");
        Assert.True(transport.Child.HasExited, "the stranded child must be terminated, not left suspended");
    }

    [Fact]
    public void Progress_events_reach_the_callback_before_done()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "progress");
        var seen = new List<(int Percent, string Stage)>();
        options = options with { Progress = (percent, stage) => seen.Add((percent, stage)) };
        ScriptStarted(transport, (child, request) =>
        {
            child.Stdout.Enqueue(Line(1, CorrelationIdOf(request), "progress", percent: 42, stage: "tagging"));
            CommitAndReportDone(child, options, request);
        });

        WorkerRunOutcome outcome = new BookNlpWorkerClient(transport).Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        Assert.Equal([(42, "tagging")], seen);
    }

    [Fact]
    public void Worker_stderr_tail_surfaces_in_a_failure_message()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options(transport, "stderr-tail");
        ScriptStarted(transport, (child, _) =>
        {
            child.Stderr.Enqueue("Traceback (most recent call last):");
            child.Stderr.Enqueue("BookNLP crashed: bad model");
            // The failure may only render once the drain thread actually collected the lines.
            SpinWait.SpinUntil(() => child.Stderr.Drained, 5_000);
            child.Stdout.Enqueue(Line(1, null, "error", message: "model load failed"));
        });

        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Contains("Worker reported an analysis failure: model load failed.", failure.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Worker stderr tail: Traceback (most recent call last): | BookNLP crashed: bad model",
            failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Concurrent_runs_reject_only_their_own_mismatch()
    {
        WorkerRunOutcome? goodOutcome = null;
        AnalysisFailedException? badFailure = null;
        var goodThread = new Thread(() =>
        {
            var transport = new ScriptedWorkerTransport();
            WorkerRunOptions options = Options(transport, "concurrent-ok");
            ScriptStarted(transport, (child, request) => CommitAndReportDone(child, options, request));
            goodOutcome = new BookNlpWorkerClient(transport).Run(options, CancellationToken.None);
        });
        var badThread = new Thread(() =>
        {
            var transport = new ScriptedWorkerTransport();
            WorkerRunOptions options = Options(transport, "concurrent-bad");
            ScriptStarted(transport, (child, _) => child.Stdout.Enqueue(Line(1, "someone-elses-id", "done")));
            try
            {
                new BookNlpWorkerClient(transport).Run(options, CancellationToken.None);
            }
            catch (AnalysisFailedException failure)
            {
                badFailure = failure;
            }
        });
        goodThread.Start();
        badThread.Start();
        goodThread.Join(TimeSpan.FromMinutes(1));
        badThread.Join(TimeSpan.FromMinutes(1));

        Assert.NotNull(goodOutcome);
        Assert.NotNull(badFailure);
        Assert.Equal(AnalysisFailureKind.MalformedResponse, badFailure!.Kind);
    }
}
