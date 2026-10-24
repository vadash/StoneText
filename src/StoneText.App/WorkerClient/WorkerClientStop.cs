namespace StoneText.App.WorkerClient;

/// <summary>Why the protocol machine stopped short of a completed run; the machine-level truth
/// the adapter renders as its own typed failure.</summary>
internal enum WorkerStopReason
{
    SpawnFailed,
    JobAssignmentFailed,
    HandshakeTimeout,
    HandshakeStdoutClosed,
    HandshakeErrorEvent,
    HandshakeUnexpectedEvent,
    MalformedLine,
    ProtocolMismatch,
    CorrelationMismatch,
    SecondHandshake,
    UnknownEvent,
    StdoutClosedBeforeDone,
    WorkerErrorEvent,
    TotalTimeoutExceeded,
    WorkerCancelledEvent,
    ClientCancel,
    NoExitAfterDone,
    ExitCodeAfterDone,
    MissingResultFile,
}

/// <summary>
/// The neutral stop of the protocol machine: the machine-level reason plus the raw facts an
/// adapter needs to render its own typed failure — a captured detail fragment (raw line, worker
/// message, file path, or spawn/assignment error text), the rendered stderr tail, EOF and exit
/// code disambiguation, the mismatched protocol version, the mismatched done correlation id, the
/// exceeded time budget, and the raw stdout line behind a worker error-event stop.
/// <see cref="Exception.Message"/> carries the raw detail only; the
/// adapter owns the user-facing wording. Carries no client-specific vocabulary.
/// </summary>
internal sealed class WorkerClientStopException(WorkerStopReason reason, string detail, string stderrTail) :
    Exception(detail)
{
    public WorkerStopReason Reason { get; } = reason;

    public string Detail { get; } = detail;

    public string StdErrTail { get; } = stderrTail;

    /// <summary>Whether the worker had already exited when stdout closed; EOF disambiguation.</summary>
    public bool WorkerHadExited { get; init; }

    public int ExitCode { get; init; }

    /// <summary>Whether the exit code may be shown with an EOF failure: the handshake spoke the
    /// expected protocol version, so the code describes this protocol's worker.</summary>
    public bool ShowExitCode { get; init; }

    public int? SpokenProtocol { get; init; }

    public string? DoneCorrelationId { get; init; }

    /// <summary>The raw stdout line behind a worker error-event stop (handshake or mid-run);
    /// adapters whose error events carry shapes beyond the common one re-parse it with their
    /// own wire types.</summary>
    public string? RawEventLine { get; init; }

    public TimeSpan? TimeBudget { get; init; }
}
