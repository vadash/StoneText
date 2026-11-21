using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serilog;

namespace StoneText.App.WorkerClient;

/// <summary>
/// The protocol state machine every worker client shares: it starts the worker suspended, assigns
/// it to the transport's kill-on-close job before it resumes, waits for the versioned handshake,
/// drives the event loop under a total-timeout deadline with a one-second poll, and cancels
/// gracefully before terminating. Every abnormal path — malformed line, version mismatch,
/// premature EOF, bad exit, deadline, correlation mismatch, cancellation — is a typed neutral
/// stop that can never read as completion. The worker must have exited before a completed run
/// returns its result. Stops carry machine facts only; the owning adapter renders the messages.
/// </summary>
internal sealed class WorkerClientMachine(IWorkerTransport transport)
{
    private static readonly ILogger Log = Serilog.Log.ForContext<WorkerClientMachine>();

    private const int StdErrTailLines = 100;

    private const string TimeoutSentinel = "\0__timeout__";

    public WorkerClientDone Run(WorkerClientRun run, CancellationToken cancellation)
    {
        IWorkerChild child;
        try
        {
            child = transport.StartSuspended(new WorkerLaunch(
                run.Executable, run.Arguments, run.WorkingDirectory, run.EnvironmentOverrides));
        }
        catch (Exception error)
        {
            // Neither start failure message ever carries a stderr tail: nothing was drained.
            throw new WorkerClientStopException(WorkerStopReason.SpawnFailed, error.Message, "");
        }

        var elapsed = Stopwatch.StartNew();
        Log.Debug(
            "Worker {WorkerEvent}: pid {ProcessId}, {Executable} {Arguments} in {WorkingDirectory}.",
            "spawn",
            child.ProcessId,
            run.Executable,
            run.Arguments,
            run.WorkingDirectory);

        run.ProcessStarted?.Invoke(child.ProcessId);

        var stderrTail = new ConcurrentQueue<string>();
        using (child)
        {
            try
            {
                IWorkerSuspension suspension = child.Suspension;
                try
                {
                    try
                    {
                        transport.AssignToJob(child.ProcessHandle);
                    }
                    catch (Exception error)
                    {
                        // The child is suspended and outside the job. Terminate and reap it here;
                        // resuming it would run worker code with no kill-on-close protection, and
                        // leaving it suspended would strand the process and its pipes forever.
                        child.Kill();
                        child.WaitForExit(10_000);
                        throw new WorkerClientStopException(WorkerStopReason.JobAssignmentFailed, error.Message, "");
                    }
                    // From here the child is inside the job before any work runs.
                    suspension.Resume();
                }
                finally
                {
                    // Every exit releases the duplicated thread handle; Dispose never resumes.
                    suspension.Dispose();
                }

                try
                {
                    var stderrThread = new Thread(() => DrainStdErr(child.Stderr, stderrTail)) { IsBackground = true };
                    stderrThread.Start();

                    using var stdout = new StreamReader(
                        child.Stdout,
                        Encoding.UTF8,
                        detectEncodingFromByteOrderMarks: false,
                        bufferSize: 4096);
                    var lines = new LineReader(stdout);

                    try
                    {
                        WorkerClientDone done = RunCore(run, child, lines, stderrTail, cancellation);
                        LogStderrTail(child.ProcessId, done.StdErrTail);
                        return done;
                    }
                    finally
                    {
                        Reap(child);
                    }
                }
                catch
                {
                    // A failure between Resume and RunCore's own cleanup (stderr thread or stdout
                    // stream construction) leaves the worker running: terminate and reap it here so
                    // a failed run never outlives the run method, then let the cause propagate.
                    Reap(child);
                    throw;
                }
            }
            finally
            {
                LogExit(child, elapsed);
            }
        }
    }

    private WorkerClientDone RunCore(
        WorkerClientRun run,
        IWorkerChild child,
        LineReader stdout,
        ConcurrentQueue<string> stderrTail,
        CancellationToken cancellation)
    {
        WorkerLine started = ExpectEvent(
            stdout, child, stderrTail, run.HandshakeTimeout, run.ExpectedProtocol, requiredEvent: "started");
        // The client owns the correlation id; a protocol-1 "started" may carry none, and a
        // fixture may carry a placeholder, so the request always carries our own id.
        string correlationId = run.CorrelationId;

        child.WriteStdinLine(run.RequestLine);

        DateTime deadline = DateTime.UtcNow + run.TotalTimeout;
        while (true)
        {
            if (cancellation.IsCancellationRequested)
                Cancel(run, child, stdout, stderrTail);

            if (DateTime.UtcNow > deadline)
            {
                transport.TerminateJob();
                child.WaitForExit(10_000);
                throw new WorkerClientStopException(WorkerStopReason.TotalTimeoutExceeded, "", Tail(stderrTail)) { TimeBudget = run.TotalTimeout };
            }

            string? line = stdout.Read(TimeSpan.FromSeconds(1));
            if (ReferenceEquals(line, TimeoutSentinel))
                continue;
            if (line is null)
            {
                // EOF: the pipe closed. Whether the process is still alive decides the detail,
                // and a handshake that spoke the expected version may show the exit code.
                bool exited = child.WaitForExit(5_000);
                throw new WorkerClientStopException(WorkerStopReason.StdoutClosedBeforeDone, "", Tail(stderrTail))
                {
                    WorkerHadExited = exited,
                    ExitCode = child.ExitCode,
                    ShowExitCode = started.Protocol == run.ExpectedProtocol,
                };
            }

            WorkerLine parsed = ParseEvent(line, stderrTail);
            if (parsed.Protocol != run.ExpectedProtocol)
            {
                transport.TerminateJob();
                throw new WorkerClientStopException(WorkerStopReason.ProtocolMismatch, "", Tail(stderrTail)) { SpokenProtocol = parsed.Protocol };
            }

            switch (parsed.Event)
            {
                case "done":
                    // A done event belongs to exactly one request. An id that does not match the
                    // client-issued correlation id is a protocol fault: never completion.
                    if (!string.Equals(parsed.Id, correlationId, StringComparison.Ordinal))
                    {
                        throw new WorkerClientStopException(WorkerStopReason.CorrelationMismatch, "", Tail(stderrTail)) { DoneCorrelationId = parsed.Id };
                    }
                    return Finish(run, child, stderrTail, parsed, line);
                case "progress":
                    // Coarse phase update: never a completion, never a failure — UI state only.
                    run.Progress?.Invoke(parsed.Percent ?? 0, parsed.Stage ?? "");
                    continue;
                case "error":
                    child.WaitForExit((int)run.ExitTimeout.TotalMilliseconds);
                    throw new WorkerClientStopException(WorkerStopReason.WorkerErrorEvent, parsed.Message ?? "(no detail)", Tail(stderrTail)) { RawEventLine = line };
                case "cancelled":
                    child.WaitForExit((int)run.ExitTimeout.TotalMilliseconds);
                    throw Stop(WorkerStopReason.WorkerCancelledEvent, "", stderrTail);
                case "started":
                    throw Stop(WorkerStopReason.SecondHandshake, "", stderrTail);
                default:
                    throw Stop(WorkerStopReason.UnknownEvent, Truncate(line), stderrTail);
            }
        }
    }

    private void Cancel(WorkerClientRun run, IWorkerChild child, LineReader stdout, ConcurrentQueue<string> stderrTail)
    {
        try
        {
            child.WriteStdinLine(run.CancelLine);
        }
        catch (System.IO.IOException)
        {
            // stdin closed: the worker is already gone or dying; the kill below settles it.
        }

        DateTime grace = DateTime.UtcNow + run.CancelGracePeriod;
        while (DateTime.UtcNow < grace)
        {
            if (child.WaitForExit(100))
                break;
            string? line = stdout.Read(TimeSpan.Zero);
            if (!ReferenceEquals(line, TimeoutSentinel))
            {
                WorkerLine? parsed = line is null ? null : TryQuietParse(line);
                if (parsed?.Event is "cancelled" or "done")
                    break;
            }
        }

        if (!child.WaitForExit(0))
        {
            transport.TerminateJob();
            child.WaitForExit(10_000);
        }
        // The worker may have crossed its own cancel check in a race and committed the result
        // anyway (done observed during the grace window). Cancellation promises no committed
        // state: whatever landed on disk is discarded here, in the single cancel choke point.
        WorkerClientLaunch.DiscardCommittedResult(run.CommittedResultFile);
        throw Stop(WorkerStopReason.ClientCancel, "", stderrTail);
    }

    private WorkerClientDone Finish(
        WorkerClientRun run,
        IWorkerChild child,
        ConcurrentQueue<string> stderrTail,
        WorkerLine done,
        string doneLine)
    {
        // The worker must exit before the run yields its result; a worker that stays resident
        // after reporting done is a failure, not a completed run.
        if (!child.WaitForExit((int)run.ExitTimeout.TotalMilliseconds))
        {
            transport.TerminateJob();
            throw Stop(WorkerStopReason.NoExitAfterDone, "", stderrTail);
        }
        if (child.ExitCode != 0)
        {
            throw new WorkerClientStopException(WorkerStopReason.ExitCodeAfterDone, "", Tail(stderrTail)) { ExitCode = child.ExitCode };
        }
        if (run.CommittedResultFile is not null && !File.Exists(run.CommittedResultFile))
        {
            throw Stop(WorkerStopReason.MissingResultFile, run.CommittedResultFile, stderrTail);
        }
        return new WorkerClientDone(done.Id ?? "", done, doneLine, stderrTail.ToArray());
    }

    private WorkerLine ExpectEvent(
        LineReader stdout,
        IWorkerChild child,
        ConcurrentQueue<string> stderrTail,
        TimeSpan timeout,
        int expectedProtocol,
        string requiredEvent)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            string? line = stdout.Read(TimeSpan.FromMilliseconds(250));
            if (ReferenceEquals(line, TimeoutSentinel))
            {
                if (DateTime.UtcNow > deadline)
                {
                    transport.TerminateJob();
                    child.WaitForExit(10_000);
                    throw Stop(
                        WorkerStopReason.HandshakeTimeout,
                        $"no {requiredEvent} event within {timeout.TotalSeconds:F0}s",
                        stderrTail);
                }
                continue;
            }
            if (line is null)
            {
                bool exited = child.WaitForExit(5_000);
                throw Stop(
                    WorkerStopReason.HandshakeStdoutClosed,
                    $"stdout closed before the {requiredEvent} event" + (exited ? $" (exit code {child.ExitCode})" : ""),
                    stderrTail);
            }
            WorkerLine parsed = ParseEvent(line, stderrTail);
            if (parsed.Protocol != expectedProtocol)
            {
                transport.TerminateJob();
                throw new WorkerClientStopException(WorkerStopReason.ProtocolMismatch, "", Tail(stderrTail)) { SpokenProtocol = parsed.Protocol };
            }
            if (parsed.Event == requiredEvent)
                return parsed;
            if (parsed.Event == "error")
                throw new WorkerClientStopException(WorkerStopReason.HandshakeErrorEvent, parsed.Message ?? "(no detail)", Tail(stderrTail)) { RawEventLine = line };
            throw Stop(WorkerStopReason.HandshakeUnexpectedEvent, $"expected {requiredEvent}, got '{Truncate(line)}'", stderrTail);
        }
    }

    /// <summary>Single-flight stdout line reader: at most one read is in flight at any time, so a
    /// timed out read stays pending and the next call resumes it instead of overlapping operations.</summary>
    private sealed class LineReader(StreamReader stream)
    {
        private Task<string?>? _pending;

        public string? Read(TimeSpan wait)
        {
            Task<string?> read = _pending ??= stream.ReadLineAsync();
            if (wait == TimeSpan.Zero && !read.IsCompleted)
                return TimeoutSentinel;
            if (Task.WaitAny(new[] { (Task)read }, wait) != 0)
                return TimeoutSentinel;
            _pending = null;
            return read.GetAwaiter().GetResult();
        }
    }

    /// <summary>Kill-and-reap fallback: a child that has not exited is terminated, then reaped
    /// with a bounded wait so no run outlives its worker.</summary>
    private static void Reap(IWorkerChild child)
    {
        if (!child.WaitForExit(0))
        {
            child.Kill();
            child.WaitForExit(10_000);
        }
    }

    private static WorkerLine ParseEvent(string line, ConcurrentQueue<string> stderrTail)
    {
        WorkerLine? parsed;
        try
        {
            parsed = WorkerLines.Parse(line);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null || parsed.Event is null)
        {
            throw Stop(WorkerStopReason.MalformedLine, Truncate(line), stderrTail);
        }
        return parsed;
    }

    private static WorkerLine? TryQuietParse(string line)
    {
        try
        {
            return WorkerLines.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void DrainStdErr(Stream source, ConcurrentQueue<string> tail)
    {
        try
        {
            using var stderr = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            string? line;
            while ((line = stderr.ReadLine()) is not null)
            {
                tail.Enqueue(line);
                while (tail.Count > StdErrTailLines)
                    tail.TryDequeue(out _);
            }
        }
        catch
        {
            // The pipe died with the child; the tail collected so far stays available.
        }
    }

    private static WorkerClientStopException Stop(WorkerStopReason reason, string detail, ConcurrentQueue<string> stderrTail) =>
        new(reason, detail, Tail(stderrTail));

    private static void LogExit(IWorkerChild child, Stopwatch elapsed)
    {
        if (child.WaitForExit(0))
        {
            Log.Debug(
                "Worker {WorkerEvent}: pid {ProcessId} exited with code {ExitCode} after {ElapsedMs} ms.",
                "exit",
                child.ProcessId,
                child.ExitCode,
                elapsed.ElapsedMilliseconds);
            return;
        }

        Log.Debug(
            "Worker {WorkerEvent}: pid {ProcessId} did not exit after {ElapsedMs} ms.",
            "exit",
            child.ProcessId,
            elapsed.ElapsedMilliseconds);
    }

    private static void LogStderrTail(int processId, IReadOnlyList<string> stderrTail)
    {
        if (stderrTail.Count == 0)
            return;
        Log.Debug(
            "Worker {WorkerEvent}: pid {ProcessId}, stderr tail: {StderrTail}.",
            "stderr-tail",
            processId,
            Truncate(string.Join(" | ", stderrTail.TakeLast(5))));
    }

    private static string Tail(ConcurrentQueue<string> stderrTail) =>
        stderrTail.IsEmpty ? "Worker stderr was empty." :
        "Worker stderr tail: " + Truncate(string.Join(" | ", stderrTail.TakeLast(5)));

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000] + "…";
}
