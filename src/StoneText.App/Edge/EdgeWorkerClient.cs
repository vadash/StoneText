using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;

namespace StoneText.App.Edge;

/// <summary>One Edge worker run: the worker script, its launch arguments, the single request
/// line with its client-issued correlation id, and the caller-owned file the worker may commit.</summary>
public sealed record EdgeWorkerRunOptions
{
    public required string PythonExecutable { get; init; }

    public required string WorkerScript { get; init; }

    public string WorkerArguments { get; init; } = "";

    public required string WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> ChildEnvironment { get; init; } =
        new Dictionary<string, string>();

    /// <summary>The one request this one-shot worker serves; the correlation id inside it must
    /// equal <see cref="CorrelationId"/>.</summary>
    public required string RequestLine { get; init; }

    public required string CorrelationId { get; init; }

    /// <summary>The output file the worker commits atomically on success; verified after done
    /// and discarded after cancellation. Null for operations without a file result.</summary>
    public string? CommittedResultFile { get; init; }

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(30);
}

public sealed record EdgeWorkerOutcome(
    string CorrelationId,
    EdgeProtocol.EdgeWorkerEvent DoneEvent,
    IReadOnlyList<string> StdErrTail);

/// <summary>
/// Speaks the Edge worker protocol over one real one-shot worker process: the child starts
/// suspended and joins the caller's kill-on-close job before it resumes, stdout carries
/// protocol only while stderr is drained to a tail, and every abnormal path — malformed
/// response, version mismatch, premature EOF, early exit, cancellation — is a typed visible
/// failure that can never read as completion. Cancellation is its own outcome, thrown as
/// <see cref="OperationCanceledException"/>; no partial output survives it.
/// </summary>
public sealed class EdgeWorkerClient
{
    private const int StdErrTailLines = 100;

    private readonly JobObject _job;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public EdgeWorkerClient(JobObject job) => _job = job;

    public EdgeWorkerOutcome Run(EdgeWorkerRunOptions options, CancellationToken cancellation)
    {
        WinProcess.StartedChild child;
        WinProcess.ISuspendedChildResumer resume;
        try
        {
            child = WinProcess.StartSuspended(
                options.PythonExecutable,
                // -I: isolated mode on top of the bundle's ._pth — no user site, no PYTHONPATH,
                // no PYTHONHOME, no ambient machine state reaches the worker even if a ._pth
                // line is later edited wrong.
                $"-I -X utf8 \"{options.WorkerScript}\" {options.WorkerArguments}".TrimEnd(),
                options.WorkingDirectory,
                WinProcess.MergedEnvironment(options.ChildEnvironment),
                out resume);
        }
        catch (Exception error)
        {
            throw new EdgeFailedException($"Could not start the Edge worker: {error.Message}", EdgeFailureKind.SpawnFailed);
        }

        CurrentWorkerProcessId = child.ProcessId;

        var stderrTail = new ConcurrentQueue<string>();
        using (child)
        {
            try
            {
                try
                {
                    _job.Assign(child.ProcessHandle);
                }
                catch (Exception error)
                {
                    // The child is suspended and outside the job. Terminate and reap it here;
                    // resuming it would run worker code with no kill-on-close protection, and
                    // leaving it suspended would strand the process and its pipes forever.
                    child.Kill();
                    child.WaitForExit(10_000);
                    throw new EdgeFailedException(
                        $"Could not assign the Edge worker to its job: {error.Message}",
                        EdgeFailureKind.JobAssignmentFailed);
                }
                // From here the child is inside the job before any work runs.
                resume.Resume();
            }
            finally
            {
                // Every exit releases the duplicated thread handle; Dispose never resumes.
                resume.Dispose();
            }

            try
            {
                var stderrThread = new Thread(() => DrainStdErr(child, stderrTail)) { IsBackground = true };
                stderrThread.Start();

                using var stdoutStream = new StreamReader(
                    new FileStream(new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 4096);
                var stdout = new LineReader(stdoutStream);

                try
                {
                    return RunCore(options, cancellation, child, stdout, stderrTail);
                }
                finally
                {
                    if (!child.WaitForExit(0))
                    {
                        child.Kill();
                        child.WaitForExit(10_000);
                    }
                }
            }
            catch
            {
                // A failure between Resume and RunCore's own cleanup (stderr thread or stdout
                // stream construction) leaves the worker running: terminate and reap it here so
                // a failed run never outlives the run method, then let the cause propagate.
                if (!child.WaitForExit(0))
                {
                    child.Kill();
                    child.WaitForExit(10_000);
                }
                throw;
            }
        }
    }

    private EdgeWorkerOutcome RunCore(
        EdgeWorkerRunOptions options,
        CancellationToken cancellation,
        WinProcess.StartedChild child,
        LineReader stdout,
        ConcurrentQueue<string> stderrTail)
    {
        EdgeProtocol.EdgeWorkerEvent started = ExpectEvent(
            stdout, child, stderrTail, options.HandshakeTimeout, requiredEvent: "started",
            failurePrefix: "Edge worker handshake failed");

        child.WriteStdinLine(options.RequestLine);

        DateTime deadline = DateTime.UtcNow + options.TotalTimeout;
        while (true)
        {
            if (cancellation.IsCancellationRequested)
                Cancel(options, child, stdout, stderrTail, cancellation);

            if (DateTime.UtcNow > deadline)
            {
                _job.Terminate();
                child.WaitForExit(10_000);
                throw new EdgeFailedException(
                    $"Edge operation exceeded its time budget of {options.TotalTimeout}. {Tail(stderrTail)}",
                    EdgeFailureKind.WorkerExited);
            }

            string? line = stdout.Read(TimeSpan.FromSeconds(1));
            if (ReferenceEquals(line, TimeoutSentinel))
                continue;
            if (line is null)
            {
                // EOF: the pipe closed. Whether the process is still alive decides the detail.
                bool exited = child.WaitForExit(5_000);
                throw new EdgeFailedException(
                    "Edge worker closed stdout before completing"
                    + (exited ? $" (exit code {child.ExitCode})" : "") + $". {Tail(stderrTail)}",
                    EdgeFailureKind.PrematureEof);
            }

            EdgeProtocol.EdgeWorkerEvent parsed = ParseEvent(line, stderrTail);
            if (parsed.IsProtocolMismatch)
            {
                _job.Terminate();
                throw new EdgeFailedException(
                    $"Edge worker protocol version mismatch: worker speaks {parsed.Protocol}, application expects {EdgeProtocol.Version}. {Tail(stderrTail)}",
                    EdgeFailureKind.VersionMismatch);
            }

            switch (parsed.Event)
            {
                case "done":
                    // A done event belongs to exactly one request. An id that does not match the
                    // client-issued correlation id is a protocol fault: never completion.
                    if (!string.Equals(parsed.Id, options.CorrelationId, StringComparison.Ordinal))
                    {
                        throw new EdgeFailedException(
                            $"Edge worker correlation mismatch: done carried id '{parsed.Id ?? "(none)"}' for request '{options.CorrelationId}'. {Tail(stderrTail)}",
                            EdgeFailureKind.MalformedResponse);
                    }
                    return Finish(options, child, stderrTail, parsed);
                case "error":
                    child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds);
                    throw WorkerReported(parsed, stderrTail);
                case "cancelled":
                    // The worker cancelled itself (its real asyncio task observed the cancel op):
                    // cancellation outcome, nothing committed, worker reaped.
                    child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds);
                    DiscardCommittedResult(options.CommittedResultFile);
                    throw Cancelled(cancellation, stderrTail);
                case "started":
                    throw new EdgeFailedException(
                        $"Edge worker sent a second handshake. {Tail(stderrTail)}",
                        EdgeFailureKind.MalformedResponse);
                default:
                    throw new EdgeFailedException(
                        $"Edge worker sent an unknown event: '{Truncate(line)}'. {Tail(stderrTail)}",
                        EdgeFailureKind.MalformedResponse);
            }
        }
    }

    /// <summary>
    /// Graceful cancel first: the worker cancels its real asyncio task and discards its partial
    /// output. After the grace window the job terminates it. Whatever the worker committed in a
    /// race is discarded here, in the single cancel choke point; the outcome is always
    /// cancellation, never a failure and never completion.
    /// </summary>
    private void Cancel(
        EdgeWorkerRunOptions options,
        WinProcess.StartedChild child,
        LineReader stdout,
        ConcurrentQueue<string> stderrTail,
        CancellationToken cancellation)
    {
        try
        {
            child.WriteStdinLine(EdgeProtocol.CancelRequest(options.CorrelationId));
        }
        catch (System.IO.IOException)
        {
            // stdin closed: the worker is already gone or dying; the kill below settles it.
        }

        DateTime grace = DateTime.UtcNow + options.CancelGracePeriod;
        while (DateTime.UtcNow < grace)
        {
            if (child.WaitForExit(100))
                break;
            string? line = stdout.Read(TimeSpan.Zero);
            if (!ReferenceEquals(line, TimeoutSentinel))
            {
                EdgeProtocol.EdgeWorkerEvent? parsed = line is null ? null : TryQuietParse(line);
                if (parsed?.Event is "cancelled" or "done")
                    break;
            }
        }

        if (!child.WaitForExit(0))
        {
            _job.Terminate();
            child.WaitForExit(10_000);
        }
        DiscardCommittedResult(options.CommittedResultFile);
        throw Cancelled(cancellation, stderrTail);
    }

    private static OperationCanceledException Cancelled(CancellationToken cancellation, ConcurrentQueue<string> stderrTail) =>
        new($"Edge synthesis was cancelled; no output was committed. {Tail(stderrTail)}", cancellation);

    /// <summary>Deletes a worker-committed output file after a cancel; best effort by design —
    /// the cancel outcome itself must not depend on the delete succeeding.</summary>
    private static void DiscardCommittedResult(string? resultFile)
    {
        if (resultFile is null)
            return;
        try
        {
            if (File.Exists(resultFile))
                File.Delete(resultFile);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private EdgeWorkerOutcome Finish(
        EdgeWorkerRunOptions options,
        WinProcess.StartedChild child,
        ConcurrentQueue<string> stderrTail,
        EdgeProtocol.EdgeWorkerEvent done)
    {
        // The worker must exit before the operation yields its result; a worker that stays
        // resident after reporting done is a failure, not a completed operation.
        if (!child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds))
        {
            _job.Terminate();
            throw new EdgeFailedException(
                $"Edge worker did not exit after reporting completion. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerExited);
        }
        if (child.ExitCode != 0)
        {
            throw new EdgeFailedException(
                $"Edge worker exited with code {child.ExitCode} after reporting completion. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerExited);
        }
        if (options.CommittedResultFile is not null && !File.Exists(options.CommittedResultFile))
        {
            throw new EdgeFailedException(
                $"Edge worker reported completion but wrote no output file: {options.CommittedResultFile}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported);
        }
        return new EdgeWorkerOutcome(done.Id ?? "", done, stderrTail.ToArray());
    }

    private static EdgeFailedException WorkerReported(EdgeProtocol.EdgeWorkerEvent error, ConcurrentQueue<string> stderrTail)
    {
        string detail = error.Message ?? "(no detail)";
        return error.Category switch
        {
            EdgeProtocol.CategoryProviderUnavailable => new EdgeFailedException(
                $"Edge provider unavailable: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable),
            EdgeProtocol.CategoryVoiceUnusable => new EdgeFailedException(
                $"Edge voice unusable: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable),
            EdgeProtocol.CategoryInvalidRequest => new EdgeFailedException(
                $"Edge request invalid: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest),
            EdgeProtocol.CategorySynthesis => new EdgeFailedException(
                $"Edge synthesis failed: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.Synthesis),
            EdgeProtocol.CategoryLocalOutput => new EdgeFailedException(
                $"Edge local output failed: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.LocalOutput),
            _ => new EdgeFailedException(
                $"Edge worker reported an unnamed failure: {detail}. {Tail(stderrTail)}",
                EdgeFailureKind.WorkerReported),
        };
    }

    private EdgeProtocol.EdgeWorkerEvent ExpectEvent(
        LineReader stdout,
        WinProcess.StartedChild child,
        ConcurrentQueue<string> stderrTail,
        TimeSpan timeout,
        string requiredEvent,
        string failurePrefix)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            string? line = stdout.Read(TimeSpan.FromMilliseconds(250));
            if (ReferenceEquals(line, TimeoutSentinel))
            {
                if (DateTime.UtcNow > deadline)
                {
                    _job.Terminate();
                    child.WaitForExit(10_000);
                    throw new EdgeFailedException(
                        $"{failurePrefix}: no {requiredEvent} event within {timeout.TotalSeconds:F0}s. {Tail(stderrTail)}",
                        EdgeFailureKind.PrematureEof);
                }
                continue;
            }
            if (line is null)
            {
                bool exited = child.WaitForExit(5_000);
                throw new EdgeFailedException(
                    $"{failurePrefix}: stdout closed before the {requiredEvent} event"
                    + (exited ? $" (exit code {child.ExitCode})" : "") + $". {Tail(stderrTail)}",
                    EdgeFailureKind.PrematureEof);
            }
            EdgeProtocol.EdgeWorkerEvent parsed = ParseEvent(line, stderrTail);
            if (parsed.IsProtocolMismatch)
            {
                _job.Terminate();
                throw new EdgeFailedException(
                    $"Edge worker protocol version mismatch: worker speaks {parsed.Protocol}, application expects {EdgeProtocol.Version}. {Tail(stderrTail)}",
                    EdgeFailureKind.VersionMismatch);
            }
            if (parsed.Event == requiredEvent)
                return parsed;
            if (parsed.Event == "error")
                throw WorkerReported(parsed, stderrTail);
            throw new EdgeFailedException(
                $"{failurePrefix}: expected {requiredEvent}, got '{Truncate(line)}'. {Tail(stderrTail)}",
                EdgeFailureKind.MalformedResponse);
        }
    }

    private const string TimeoutSentinel = "\0__timeout__";

    /// <summary>
    /// Single-flight stdout line reader: at most one read is in flight at any time, so a timed
    /// out read stays pending and the next call resumes it instead of overlapping operations.
    /// </summary>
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

    private static EdgeProtocol.EdgeWorkerEvent ParseEvent(string line, ConcurrentQueue<string> stderrTail)
    {
        EdgeProtocol.EdgeWorkerEvent? parsed;
        try
        {
            parsed = EdgeProtocol.Parse(line);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null || parsed.Event is null)
        {
            throw new EdgeFailedException(
                $"Malformed Edge worker response: '{Truncate(line)}'. {Tail(stderrTail)}",
                EdgeFailureKind.MalformedResponse);
        }
        return parsed;
    }

    private static EdgeProtocol.EdgeWorkerEvent? TryQuietParse(string line)
    {
        try
        {
            return EdgeProtocol.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void DrainStdErr(WinProcess.StartedChild child, ConcurrentQueue<string> tail)
    {
        try
        {
            using var stderr = new StreamReader(
                new FileStream(new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096);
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

    private static string Tail(ConcurrentQueue<string> stderrTail) =>
        stderrTail.IsEmpty ? "Worker stderr was empty." :
        "Worker stderr tail: " + Truncate(string.Join(" | ", stderrTail.TakeLast(5)));

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000] + "…";
}
