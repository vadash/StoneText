using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serilog;

namespace StoneText.App.WorkerClient;

/// <summary>
/// The resident counterpart of <see cref="WorkerClientMachine"/>: one worker process serves many
/// request lines over one protocol session. The session rule is that a clean round leaves the
/// worker running, while a process-level protocol fault ends that worker, never the session: the
/// next send spawns a fresh child in the same caller-owned job. A worker error event is a
/// round-level failure only, because the worker answers it and keeps serving.
/// <para>The session starts lazily on the first send. Starting reuses the shared machine's order
/// exactly: spawn suspended, assign to the kill-on-close job, resume, then require one versioned
/// <c>started</c> event. Every stop rebuilds the stdout reader and stderr tail together with the
/// process, so no state from a dead worker can leak into the next round.</para>
/// </summary>
internal sealed class ResidentWorkerClient : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<ResidentWorkerClient>();

    private const int StdErrTailLines = 100;

    private const string TimeoutSentinel = "\0__timeout__";

    private static readonly TimeSpan ReadPoll = TimeSpan.FromMilliseconds(50);

    private readonly IWorkerTransport _transport;

    private readonly WorkerLaunch _launch;

    private readonly int _expectedProtocol;

    private readonly TimeSpan _handshakeTimeout;

    private readonly TimeSpan _totalTimeout;

    private Session? _session;

    private bool _disposed;

    public ResidentWorkerClient(
        IWorkerTransport transport,
        WorkerLaunchOptions launch,
        int expectedProtocol,
        TimeSpan handshakeTimeout,
        TimeSpan totalTimeout)
    {
        _transport = transport;
        _launch = new WorkerLaunch(
            launch.PythonExecutable,
            WorkerClientLaunch.Arguments(launch),
            launch.WorkingDirectory,
            launch.ChildEnvironment);
        _expectedProtocol = expectedProtocol;
        _handshakeTimeout = handshakeTimeout;
        _totalTimeout = totalTimeout;
    }

    /// <summary>The resident worker's pid, or 0 before the first send and after any stop.</summary>
    public int CurrentProcessId { get; private set; }

    /// <summary>Optional receiver of coarse worker phase updates (percent 0-100, stage label).</summary>
    public Action<int, string>? Progress { get; set; }

    // The existing four-argument send keeps its call shape, so the optional cooperative cancel
    // facts follow the cancellation token.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design", "CA1068:CancellationToken parameters must come last",
        Justification = "Existing four-argument send callers pass the cancellation token last.")]
    public WorkerClientDone Send(
        string requestLine,
        string correlationId,
        string? committedResultFile,
        CancellationToken cancellation,
        string? cancelLine = null,
        TimeSpan cancelGracePeriod = default)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (true)
            {
                Session session = EnsureSession();
                bool reused = session.Reused;
                try
                {
                    session.Child.WriteStdinLine(requestLine);
                }
                catch (IOException error)
                {
                    if (reused)
                    {
                        // The previous round's worker exited on its own just as this request arrived.
                        StopSession(session);
                        continue;
                    }
                    // stdin closed under us: the worker died between the liveness check and the write.
                    throw Fatal(session, new WorkerClientStopException(
                        WorkerStopReason.StdoutClosedBeforeDone,
                        error.Message,
                        Tail(session.StderrTail))
                    {
                        WorkerHadExited = session.Child.WaitForExit(5_000),
                        ExitCode = session.Child.ExitCode,
                        ShowExitCode = true,
                    });
                }

                bool sawLine = false;
                try
                {
                    return ReadRound(
                        session,
                        correlationId,
                        committedResultFile,
                        cancelLine,
                        cancelGracePeriod,
                        cancellation,
                        ref sawLine);
                }
                catch (WorkerClientStopException stop) when (
                    reused
                    && !sawLine
                    && stop.Reason == WorkerStopReason.StdoutClosedBeforeDone)
                {
                    // A one-shot worker that finished its previous round exited before accepting
                    // this request; the next send spawns a fresh child in the same job.
                    StopSession(session);
                    continue;
                }
            }
        }
        catch
        {
            // A failed round promises no committed state: discard any file the worker raced into
            // place before the stop, whichever stop path ended the round.
            WorkerClientLaunch.DiscardCommittedResult(committedResultFile);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _transport.TerminateJob();
        StopSession(_session);
    }

    private Session EnsureSession()
    {
        if (_session is not null && !_session.Child.WaitForExit(0))
        {
            _session.Reused = true;
            return _session;
        }
        // A worker that exited on its own is reaped here so its pipes and handles do not outlive
        // the round that observed its clean done.
        StopSession(_session);
        return _session = Start();
    }

    private Session Start()
    {
        var elapsed = Stopwatch.StartNew();
        IWorkerChild child;
        try
        {
            child = _transport.StartSuspended(_launch);
        }
        catch (Exception error)
        {
            // A refused spawn leaves no process and nothing to drain.
            throw new WorkerClientStopException(WorkerStopReason.SpawnFailed, error.Message, "");
        }

        CurrentProcessId = child.ProcessId;
        var stderrTail = new ConcurrentQueue<string>();
        try
        {
            try
            {
                _transport.AssignToJob(child.ProcessHandle);
            }
            catch (Exception error)
            {
                // The child is suspended and outside the job; it must never run unprotected.
                child.Kill();
                child.WaitForExit(10_000);
                throw new WorkerClientStopException(WorkerStopReason.JobAssignmentFailed, error.Message, "");
            }
            // From here the child is inside the job before any worker code runs.
            child.Suspension.Resume();
        }
        catch
        {
            child.Dispose();
            CurrentProcessId = 0;
            throw;
        }
        finally
        {
            child.Suspension.Dispose();
        }

        var stderrThread = new Thread(() => DrainStdErr(child.Stderr, stderrTail)) { IsBackground = true };
        stderrThread.Start();

        var stdout = new StreamReader(
            child.Stdout,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 4096);
        var session = new Session(child, stdout, new LineReader(stdout), stderrTail, elapsed);
        try
        {
            ExpectStarted(session);
            session.Announced = true;
            Log.Information(
                "Resident worker {WorkerEvent}: pid {ProcessId}, {Executable} {Arguments} in {WorkingDirectory}.",
                "spawn",
                child.ProcessId,
                _launch.Executable,
                _launch.Arguments,
                _launch.WorkingDirectory);
            return session;
        }
        catch
        {
            session.Dispose();
            CurrentProcessId = 0;
            throw;
        }
    }

    private void ExpectStarted(Session session)
    {
        DateTime deadline = DateTime.UtcNow + _handshakeTimeout;
        while (true)
        {
            string? line = session.Lines.Read(TimeSpan.FromMilliseconds(250));
            if (ReferenceEquals(line, TimeoutSentinel))
            {
                if (DateTime.UtcNow > deadline)
                {
                    _transport.TerminateJob();
                    session.Child.WaitForExit(10_000);
                    throw new WorkerClientStopException(
                        WorkerStopReason.HandshakeTimeout,
                        $"no started event within {_handshakeTimeout.TotalSeconds:F0}s",
                        Tail(session.StderrTail));
                }
                continue;
            }
            if (line is null)
            {
                bool exited = session.Child.WaitForExit(5_000);
                throw new WorkerClientStopException(
                    WorkerStopReason.HandshakeStdoutClosed,
                    "stdout closed before the started event" + (exited ? $" (exit code {session.Child.ExitCode})" : ""),
                    Tail(session.StderrTail));
            }

            WorkerLine parsed = ParseEvent(line, session.StderrTail);
            if (parsed.Protocol != _expectedProtocol)
            {
                _transport.TerminateJob();
                throw new WorkerClientStopException(WorkerStopReason.ProtocolMismatch, "", Tail(session.StderrTail))
                {
                    SpokenProtocol = parsed.Protocol,
                };
            }
            if (parsed.Event == "started")
                return;
            if (parsed.Event == "error")
            {
                throw new WorkerClientStopException(
                    WorkerStopReason.HandshakeErrorEvent,
                    parsed.Message ?? "(no detail)",
                    Tail(session.StderrTail))
                {
                    RawEventLine = line,
                };
            }
            throw new WorkerClientStopException(
                WorkerStopReason.HandshakeUnexpectedEvent,
                $"expected started, got '{Truncate(line)}'",
                Tail(session.StderrTail));
        }
    }

    private WorkerClientDone ReadRound(
        Session session,
        string correlationId,
        string? committedResultFile,
        string? cancelLine,
        TimeSpan cancelGracePeriod,
        CancellationToken cancellation,
        ref bool sawLine)
    {
        DateTime deadline = DateTime.UtcNow + _totalTimeout;
        while (true)
        {
            if (cancellation.IsCancellationRequested)
            {
                if (cancelLine is not null)
                    CooperativeCancel(session, correlationId, cancelLine, cancelGracePeriod);
                _transport.TerminateJob();
                StopSession(session);
                throw new WorkerClientStopException(WorkerStopReason.ClientCancel, "", Tail(session.StderrTail));
            }

            if (DateTime.UtcNow > deadline)
            {
                _transport.TerminateJob();
                StopSession(session);
                throw new WorkerClientStopException(WorkerStopReason.TotalTimeoutExceeded, "", Tail(session.StderrTail))
                {
                    TimeBudget = _totalTimeout,
                };
            }

            ClassifiedLine reading = ReadClassifiedLine(session, ReadPoll);
            if (reading.Kind == LineKind.Timeout)
                continue;
            if (reading.Kind == LineKind.EndOfStream)
            {
                bool exited = session.Child.WaitForExit(5_000);
                throw Fatal(session, new WorkerClientStopException(
                    WorkerStopReason.StdoutClosedBeforeDone,
                    "",
                    Tail(session.StderrTail))
                {
                    WorkerHadExited = exited,
                    ExitCode = session.Child.ExitCode,
                    ShowExitCode = true,
                });
            }

            sawLine = true;
            switch (reading.Kind)
            {
                case LineKind.Malformed:
                    throw Fatal(session, reading.Malformed!);
                case LineKind.ProtocolMismatch:
                    _transport.TerminateJob();
                    throw Fatal(session, new WorkerClientStopException(
                        WorkerStopReason.ProtocolMismatch,
                        "",
                        Tail(session.StderrTail))
                    {
                        SpokenProtocol = reading.Parsed!.Protocol,
                    });
                case LineKind.Done:
                    // A done event belongs to exactly one request. An id that does not match the
                    // client-issued correlation id is a protocol fault: never completion.
                    if (!string.Equals(reading.Parsed!.Id, correlationId, StringComparison.Ordinal))
                    {
                        throw Fatal(session, new WorkerClientStopException(
                            WorkerStopReason.CorrelationMismatch,
                            "",
                            Tail(session.StderrTail))
                        {
                            DoneCorrelationId = reading.Parsed!.Id,
                        });
                    }
                    return Finish(session, reading.Parsed!, reading.RawLine!, committedResultFile);
                case LineKind.Progress:
                    Progress?.Invoke(reading.Parsed!.Percent ?? 0, reading.Parsed!.Stage ?? "");
                    continue;
                case LineKind.Error:
                    // The worker names a per-request failure and keeps serving, so this ends the
                    // round only: the same process takes the next request.
                    throw new WorkerClientStopException(
                        WorkerStopReason.WorkerErrorEvent,
                        reading.Parsed!.Message ?? "(no detail)",
                        Tail(session.StderrTail))
                    {
                        RawEventLine = reading.RawLine,
                    };
                case LineKind.Started:
                    throw Fatal(session, new WorkerClientStopException(
                        WorkerStopReason.SecondHandshake,
                        "",
                        Tail(session.StderrTail)));
                case LineKind.Cancelled:
                case LineKind.Unknown:
                    throw Fatal(session, new WorkerClientStopException(
                        WorkerStopReason.UnknownEvent,
                        Truncate(reading.RawLine!),
                        Tail(session.StderrTail)));
            }
        }
    }

    /// <summary>
    /// Sends the cancel line and waits up to the grace period for this request's terminal answer.
    /// A matching <c>cancelled</c>, <c>done</c>, or <c>error</c> leaves the resident session alive;
    /// timeout, EOF, or any protocol fault hard-terminates the job and clears the session. Every
    /// outcome throws the neutral client-cancel stop, and the caller discards any raced result.
    /// </summary>
    private void CooperativeCancel(
        Session session,
        string correlationId,
        string cancelLine,
        TimeSpan cancelGracePeriod)
    {
        try
        {
            session.Child.WriteStdinLine(cancelLine);
        }
        catch (IOException)
        {
            HardStop(session);
            throw CancelStop(session);
        }

        DateTime graceDeadline = DateTime.UtcNow + (cancelGracePeriod < TimeSpan.Zero ? TimeSpan.Zero : cancelGracePeriod);
        while (true)
        {
            TimeSpan remaining = graceDeadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                HardStop(session);
                throw CancelStop(session);
            }

            ClassifiedLine reading = ReadClassifiedLine(session, remaining < ReadPoll ? remaining : ReadPoll);
            switch (reading.Kind)
            {
                case LineKind.Timeout:
                case LineKind.Progress:
                    continue;
                case LineKind.Cancelled:
                case LineKind.Done:
                case LineKind.Error:
                    if (!string.Equals(reading.Parsed!.Id, correlationId, StringComparison.Ordinal))
                    {
                        HardStop(session);
                        throw CancelStop(session);
                    }
                    throw CancelStop(session);
                case LineKind.EndOfStream:
                case LineKind.Malformed:
                case LineKind.ProtocolMismatch:
                case LineKind.Started:
                case LineKind.Unknown:
                    HardStop(session);
                    throw CancelStop(session);
            }
        }
    }

    /// <summary>
    /// Reads one stdout line and classifies it into a timeout, end of stream, parse or protocol
    /// failure, or protocol event. The caller owns its deadline and maps each outcome to the
    /// normal round's or cooperative cancellation's stop semantics.
    /// </summary>
    private ClassifiedLine ReadClassifiedLine(Session session, TimeSpan wait)
    {
        string? line = session.Lines.Read(wait);
        if (ReferenceEquals(line, TimeoutSentinel))
            return new ClassifiedLine(LineKind.Timeout);
        if (line is null)
            return new ClassifiedLine(LineKind.EndOfStream);
        try
        {
            WorkerLine parsed = ParseEvent(line, session.StderrTail);
            if (parsed.Protocol != _expectedProtocol)
                return new ClassifiedLine(LineKind.ProtocolMismatch, RawLine: line, Parsed: parsed);
            return new ClassifiedLine(ClassifyEvent(parsed.Event), RawLine: line, Parsed: parsed);
        }
        catch (WorkerClientStopException malformed)
        {
            return new ClassifiedLine(LineKind.Malformed, RawLine: line, Malformed: malformed);
        }
    }

    private static LineKind ClassifyEvent(string? workerEvent) => workerEvent switch
    {
        "progress" => LineKind.Progress,
        "done" => LineKind.Done,
        "cancelled" => LineKind.Cancelled,
        "error" => LineKind.Error,
        "started" => LineKind.Started,
        _ => LineKind.Unknown,
    };

    private enum LineKind
    {
        Timeout,
        EndOfStream,
        Malformed,
        ProtocolMismatch,
        Progress,
        Done,
        Cancelled,
        Error,
        Started,
        Unknown,
    }

    private readonly record struct ClassifiedLine(
        LineKind Kind,
        string? RawLine = null,
        WorkerLine? Parsed = null,
        WorkerClientStopException? Malformed = null);

    private void HardStop(Session session)
    {
        _transport.TerminateJob();
        StopSession(session);
    }

    private static WorkerClientStopException CancelStop(Session session) =>
        new(WorkerStopReason.ClientCancel, "", Tail(session.StderrTail));

    private WorkerClientDone Finish(
        Session session,
        WorkerLine done,
        string doneLine,
        string? committedResultFile)
    {
        if (committedResultFile is not null && !HasResult(committedResultFile))
        {
            throw Fatal(session, new WorkerClientStopException(
                WorkerStopReason.MissingResultFile,
                committedResultFile,
                Tail(session.StderrTail)));
        }
        LogStderrTail(session.Child.ProcessId, session.StderrTail);
        return new WorkerClientDone(done.Id ?? "", done, doneLine, session.StderrTail.ToArray());
    }

    private static bool HasResult(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    private WorkerClientStopException Fatal(Session session, WorkerClientStopException stop)
    {
        StopSession(session);
        return stop;
    }

    /// <summary>Ends the session's worker, never the client: a later send starts a fresh child in
    /// the same caller-owned job, which is why this only disposes the process and its pipes.</summary>
    private void StopSession(Session? session)
    {
        if (session is null || !ReferenceEquals(_session, session))
            return;
        _session = null;
        CurrentProcessId = 0;
        session.Dispose();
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
            throw new WorkerClientStopException(WorkerStopReason.MalformedLine, Truncate(line), Tail(stderrTail));
        return parsed;
    }

    private static void DrainStdErr(Stream source, ConcurrentQueue<string> tail)
    {
        try
        {
            using var reader = new StreamReader(
                source,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096);
            while (reader.ReadLine() is { } line)
            {
                tail.Enqueue(line);
                while (tail.Count > StdErrTailLines && tail.TryDequeue(out _))
                {
                }
            }
        }
        catch (IOException)
        {
            // The pipe closed under the drain: the process is gone and the tail is complete.
        }
        catch (ObjectDisposedException)
        {
            // The session disposed the child while the drain was still reading.
        }
    }

    private static void LogStderrTail(int processId, ConcurrentQueue<string> stderrTail)
    {
        if (stderrTail.IsEmpty)
            return;
        Log.Debug(
            "Resident worker {WorkerEvent}: pid {ProcessId}, stderr tail: {StderrTail}.",
            "stderr-tail",
            processId,
            Truncate(string.Join(" | ", stderrTail.TakeLast(5))));
    }

    private static string Tail(ConcurrentQueue<string> stderrTail) =>
        stderrTail.IsEmpty ? "Worker stderr was empty." :
        "Worker stderr tail: " + Truncate(string.Join(" | ", stderrTail.TakeLast(5)));

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000] + "…";

    /// <summary>One live worker plus the readers bound to its pipes. Disposing the session kills
    /// and reaps a child that has not exited, then releases the pipes.</summary>
    private sealed class Session(
        IWorkerChild child,
        StreamReader stdout,
        LineReader lines,
        ConcurrentQueue<string> stderrTail,
        Stopwatch elapsed) :
        IDisposable
    {
        public IWorkerChild Child { get; } = child;

        public LineReader Lines { get; } = lines;

        public ConcurrentQueue<string> StderrTail { get; } = stderrTail;

        public Stopwatch Elapsed { get; } = elapsed;

        public bool Announced { get; set; }

        public bool Reused { get; set; }

        public void Dispose()
        {
            stdout.Dispose();
            if (!Child.WaitForExit(0))
            {
                Child.Kill();
                Child.WaitForExit(10_000);
            }
            if (Announced)
            {
                if (Child.WaitForExit(0))
                {
                    Log.Information(
                        "Resident worker {WorkerEvent}: pid {ProcessId} exited with code {ExitCode} after {ElapsedMs} ms.",
                        "stop",
                        Child.ProcessId,
                        Child.ExitCode,
                        Elapsed.ElapsedMilliseconds);
                }
                else
                {
                    Log.Information(
                        "Resident worker {WorkerEvent}: pid {ProcessId} did not exit after {ElapsedMs} ms.",
                        "stop",
                        Child.ProcessId,
                        Elapsed.ElapsedMilliseconds);
                }
            }
            Child.Dispose();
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
}
