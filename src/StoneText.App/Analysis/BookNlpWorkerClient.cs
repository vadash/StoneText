using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;

namespace StoneText.App.Analysis;

public sealed record WorkerRunOptions
{
    public required string PythonExecutable { get; init; }

    public required string WorkerScript { get; init; }

    public string WorkerArguments { get; init; } = "";

    public required string WorkingDirectory { get; init; }

    public required IReadOnlyDictionary<string, string> ChildEnvironment { get; init; }

    public required string InputFile { get; init; }

    public required string OutputDirectory { get; init; }

    public required string ResultFile { get; init; }

    public required string ModelsRoot { get; init; }

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromHours(4);

    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Optional receiver of coarse worker phase updates (percent 0-100, stage label).</summary>
    public Action<int, string>? Progress { get; init; }
}

public sealed class WorkerRunOutcome
{
    public required string CorrelationId { get; init; }

    public required WorkerProtocol.WorkerEvent DoneEvent { get; init; }

    public required IReadOnlyList<string> StdErrTail { get; init; }
}

/// <summary>
/// Speaks the versioned JSON-lines worker protocol over one real worker process. The worker runs
/// inside the caller's kill-on-close job, stdout carries protocol only while stderr is drained
/// asynchronously, and every abnormal path — malformed response, version mismatch, premature EOF,
/// early exit, cancellation — is a typed visible failure that can never read as completion. The
/// worker must have exited before a completed run returns its result.
/// </summary>
public sealed class BookNlpWorkerClient
{
    private const int StdErrTailLines = 100;

    private readonly JobObject _job;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public BookNlpWorkerClient(JobObject job) => _job = job;

    public WorkerRunOutcome Run(WorkerRunOptions options, CancellationToken cancellation)
    {
        string correlationId = Guid.NewGuid().ToString("D");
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
            throw new AnalysisFailedException($"Could not start the BookNLP worker: {error.Message}", AnalysisFailureKind.SpawnFailed);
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
                    throw new AnalysisFailedException(
                        $"Could not assign the BookNLP worker to its job: {error.Message}",
                        AnalysisFailureKind.JobAssignmentFailed);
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
                    return RunCore(options, cancellation, child, stdout, stderrTail, correlationId);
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

    private WorkerRunOutcome RunCore(
        WorkerRunOptions options,
        CancellationToken cancellation,
        WinProcess.StartedChild child,
        LineReader stdout,
        ConcurrentQueue<string> stderrTail,
        string correlationId)
    {
        WorkerProtocol.WorkerEvent started = ExpectEvent(
            stdout, child, stderrTail, options.HandshakeTimeout, requiredEvent: "started",
            failurePrefix: "Worker handshake failed");
        // The client owns the correlation id; a protocol-1 "started" may carry none, and a
        // fixture may carry a placeholder, so the request always carries our own id.
        string handshakeId = correlationId;

        child.WriteStdinLine(WorkerProtocol.AnalyzeRequest(
            handshakeId, options.InputFile, options.OutputDirectory, options.ResultFile, options.ModelsRoot));

        DateTime deadline = DateTime.UtcNow + options.TotalTimeout;
        while (true)
        {
            if (cancellation.IsCancellationRequested)
                return Cancel(options, child, stdout, stderrTail, handshakeId);

            if (DateTime.UtcNow > deadline)
            {
                _job.Terminate();
                child.WaitForExit(10_000);
                throw new AnalysisFailedException(
                    $"Analysis exceeded its time budget of {options.TotalTimeout}. {Tail(stderrTail)}",
                    AnalysisFailureKind.WorkerExited);
            }

            string? line = stdout.Read(TimeSpan.FromSeconds(1));
            if (ReferenceEquals(line, TimeoutSentinel))
                continue;
            if (line is null)
            {
                // EOF: the pipe closed. Whether the process is still alive decides the kind.
                bool exited = child.WaitForExit(5_000);
                if (exited && started.Protocol == WorkerProtocol.Version)
                    throw new AnalysisFailedException(
                        $"Worker closed stdout before completing (exit code {child.ExitCode}). {Tail(stderrTail)}",
                        AnalysisFailureKind.PrematureEof);
                throw new AnalysisFailedException(
                    $"Worker closed stdout before completing. {Tail(stderrTail)}",
                    AnalysisFailureKind.PrematureEof);
            }

            WorkerProtocol.WorkerEvent? parsed = ParseEvent(line, stderrTail);
            if (parsed.IsProtocolMismatch)
            {
                _job.Terminate();
                throw new AnalysisFailedException(
                    $"Worker protocol version mismatch: worker speaks {parsed.Protocol}, application expects {WorkerProtocol.Version}. {Tail(stderrTail)}",
                    AnalysisFailureKind.VersionMismatch);
            }

            switch (parsed.Event)
            {
                case "done":
                    // A done event belongs to exactly one request. An id that does not match the
                    // client-issued correlation id is a protocol fault: never completion.
                    if (!string.Equals(parsed.Id, handshakeId, StringComparison.Ordinal))
                    {
                        throw new AnalysisFailedException(
                            $"Worker correlation mismatch: done carried id '{parsed.Id ?? "(none)"}' for request '{handshakeId}'. {Tail(stderrTail)}",
                            AnalysisFailureKind.MalformedResponse);
                    }
                    return Finish(options, child, stderrTail, parsed);
                case "progress":
                    // Coarse phase update: never a completion, never a failure — UI state only.
                    options.Progress?.Invoke(parsed.Percent ?? 0, parsed.Stage ?? "");
                    continue;
                case "error":
                    child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds);
                    throw new AnalysisFailedException(
                        $"Worker reported an analysis failure: {parsed.Message ?? "(no detail)"}. {Tail(stderrTail)}",
                        AnalysisFailureKind.WorkerReported);
                case "cancelled":
                    child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds);
                    throw new AnalysisFailedException(
                        $"Analysis was cancelled; no result was committed. {Tail(stderrTail)}",
                        AnalysisFailureKind.Cancelled);
                case "started":
                    throw new AnalysisFailedException(
                        $"Worker sent a second handshake. {Tail(stderrTail)}",
                        AnalysisFailureKind.MalformedResponse);
                default:
                    throw new AnalysisFailedException(
                        $"Worker sent an unknown event: '{Truncate(line)}'. {Tail(stderrTail)}",
                        AnalysisFailureKind.MalformedResponse);
            }
        }
    }

    private WorkerRunOutcome Cancel(
        WorkerRunOptions options,
        WinProcess.StartedChild child,
        LineReader stdout,
        ConcurrentQueue<string> stderrTail,
        string correlationId)
    {
        try
        {
            child.WriteStdinLine(WorkerProtocol.CancelRequest(correlationId));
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
                WorkerProtocol.WorkerEvent? parsed = line is null ? null : TryQuietParse(line);
                if (parsed?.Event is "cancelled" or "done")
                    break;
            }
        }

        if (!child.WaitForExit(0))
        {
            _job.Terminate();
            child.WaitForExit(10_000);
        }
        // The worker may have crossed its own cancel check in a race and committed the result
        // anyway (done observed during the grace window). Cancellation promises no committed
        // state: whatever landed on disk is discarded here, in the single cancel choke point.
        DiscardCommittedResult(options.ResultFile);
        throw new AnalysisFailedException(
            $"Analysis was cancelled; no result was committed. {Tail(stderrTail)}",
            AnalysisFailureKind.Cancelled);
    }

    /// <summary>Deletes a worker-committed result file after a cancel; best effort by design —
    /// the cancel outcome itself must not depend on the delete succeeding.</summary>
    private static void DiscardCommittedResult(string resultFile)
    {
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

    private WorkerRunOutcome Finish(
        WorkerRunOptions options,
        WinProcess.StartedChild child,
        ConcurrentQueue<string> stderrTail,
        WorkerProtocol.WorkerEvent done)
    {
        // The worker must exit before the analysis yields review; a worker that stays resident
        // after reporting done is a failure, not a completed analysis.
        if (!child.WaitForExit((int)options.ExitTimeout.TotalMilliseconds))
        {
            _job.Terminate();
            throw new AnalysisFailedException(
                $"Worker did not exit after reporting completion. {Tail(stderrTail)}",
                AnalysisFailureKind.WorkerExited);
        }
        if (child.ExitCode != 0)
        {
            throw new AnalysisFailedException(
                $"Worker exited with code {child.ExitCode} after reporting completion. {Tail(stderrTail)}",
                AnalysisFailureKind.WorkerExited);
        }
        if (!File.Exists(options.ResultFile))
        {
            throw new AnalysisFailedException(
                $"Worker reported completion but wrote no result file: {options.ResultFile}. {Tail(stderrTail)}",
                AnalysisFailureKind.WorkerReported);
        }
        return new WorkerRunOutcome
        {
            CorrelationId = done.Id ?? "",
            DoneEvent = done,
            StdErrTail = stderrTail.ToArray(),
        };
    }

    private WorkerProtocol.WorkerEvent ExpectEvent(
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
                    throw new AnalysisFailedException(
                        $"{failurePrefix}: no {requiredEvent} event within {timeout.TotalSeconds:F0}s. {Tail(stderrTail)}",
                        AnalysisFailureKind.PrematureEof);
                }
                continue;
            }
            if (line is null)
            {
                bool exited = child.WaitForExit(5_000);
                throw new AnalysisFailedException(
                    $"{failurePrefix}: stdout closed before the {requiredEvent} event"
                    + (exited ? $" (exit code {child.ExitCode})" : "") + $". {Tail(stderrTail)}",
                    AnalysisFailureKind.PrematureEof);
            }
            WorkerProtocol.WorkerEvent? parsed = ParseEvent(line, stderrTail);
            if (parsed.IsProtocolMismatch)
            {
                _job.Terminate();
                throw new AnalysisFailedException(
                    $"Worker protocol version mismatch: worker speaks {parsed.Protocol}, application expects {WorkerProtocol.Version}. {Tail(stderrTail)}",
                    AnalysisFailureKind.VersionMismatch);
            }
            if (parsed.Event == requiredEvent)
                return parsed;
            if (parsed.Event == "error")
                throw new AnalysisFailedException(
                    $"{failurePrefix}: worker reported {parsed.Message ?? "(no detail)"}. {Tail(stderrTail)}",
                    AnalysisFailureKind.WorkerReported);
            throw new AnalysisFailedException(
                $"{failurePrefix}: expected {requiredEvent}, got '{Truncate(line)}'. {Tail(stderrTail)}",
                AnalysisFailureKind.MalformedResponse);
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


    private static WorkerProtocol.WorkerEvent ParseEvent(string line, ConcurrentQueue<string> stderrTail)
    {
        WorkerProtocol.WorkerEvent? parsed;
        try
        {
            parsed = WorkerProtocol.Parse(line);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null || parsed.Event is null)
        {
            throw new AnalysisFailedException(
                $"Malformed worker response: '{Truncate(line)}'. {Tail(stderrTail)}",
                AnalysisFailureKind.MalformedResponse);
        }
        return parsed;
    }

    private static WorkerProtocol.WorkerEvent? TryQuietParse(string line)
    {
        try
        {
            return WorkerProtocol.Parse(line);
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
