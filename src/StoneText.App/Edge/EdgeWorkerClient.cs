using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.WorkerClient;

namespace StoneText.App.Edge;

/// <summary>One Edge worker run: the shared worker launch facts plus the single request line
/// with its client-issued correlation id, the caller-owned file the worker may commit, and the
/// four deadlines, supplied by <see cref="EdgeProviderOptions"/>.</summary>
public sealed record EdgeWorkerRunOptions : WorkerLaunchOptions
{
    /// <summary>The one request this one-shot worker serves; the correlation id inside it must
    /// equal <see cref="CorrelationId"/>.</summary>
    public required string RequestLine { get; init; }

    public required string CorrelationId { get; init; }

    /// <summary>The output file the worker commits atomically on success; verified after done
    /// and discarded after cancellation. Null for operations without a file result.</summary>
    public string? CommittedResultFile { get; init; }

    public required TimeSpan HandshakeTimeout { get; init; }

    public required TimeSpan TotalTimeout { get; init; }

    public required TimeSpan ExitTimeout { get; init; }

    public required TimeSpan CancelGracePeriod { get; init; }
}

public sealed record EdgeWorkerOutcome : WorkerRunOutcome<EdgeProtocol.EdgeWorkerEvent>
{
    public EdgeWorkerOutcome(string correlationId, EdgeProtocol.EdgeWorkerEvent doneEvent, IReadOnlyList<string> stderrTail)
        : base(correlationId, doneEvent, stderrTail)
    {
    }
}

/// <summary>
/// The Edge adapter on the shared worker-client protocol machine: it supplies the Edge cancel
/// line, hands the worker's own done line back as the protocol event, translates the machine's
/// neutral stops into the exact Edge failures this client has always thrown (same kinds, same
/// TTS failure categories, same wording), and runs the worker on a real process transport
/// inside the caller's kill-on-close job. Cancellation is its own outcome, thrown as
/// <see cref="OperationCanceledException"/>; no partial output survives it.
/// </summary>
public sealed class EdgeWorkerClient
{
    private readonly WorkerClientMachine _machine;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public EdgeWorkerClient(JobObject job) : this(new ProcessWorkerTransport(job, ChildLaunchAttributes.Low)) { }

    internal EdgeWorkerClient(IWorkerTransport transport) => _machine = new WorkerClientMachine(transport);

    public EdgeWorkerOutcome Run(EdgeWorkerRunOptions options, CancellationToken cancellation)
    {
        WorkerClientDone done;
        try
        {
            done = _machine.Run(WorkerClientLaunch.Run(
                options,
                EdgeProtocol.Version,
                requestLine: options.RequestLine,
                cancelLine: EdgeProtocol.CancelRequest(options.CorrelationId),
                correlationId: options.CorrelationId,
                committedResultFile: options.CommittedResultFile,
                progress: null,
                processStarted: pid => CurrentWorkerProcessId = pid) with
            {
                HandshakeTimeout = options.HandshakeTimeout,
                TotalTimeout = options.TotalTimeout,
                ExitTimeout = options.ExitTimeout,
                CancelGracePeriod = options.CancelGracePeriod,
            }, cancellation);
        }
        catch (WorkerClientStopException stop)
        {
            throw Translate(stop, options.CorrelationId, options.CommittedResultFile, cancellation);
        }

        return new EdgeWorkerOutcome(
            done.CorrelationId,
            EdgeProtocol.Parse(done.DoneLine)!,
            done.StdErrTail);
    }

    /// <summary>Renders the machine's neutral stops as the exact Edge failures this client has
    /// always thrown: same kinds, same categories, same wording, same stderr tails.</summary>
    internal static Exception Translate(
        WorkerClientStopException stop,
        string correlationId,
        string? committedResultFile,
        CancellationToken cancellation)
    {
        // The machine discards a raced commit only on its own client-cancel path; a worker that
        // cancels itself mid-run keeps the same no-committed-state promise here.
        if (stop.Reason == WorkerStopReason.WorkerCancelledEvent)
            WorkerClientLaunch.DiscardCommittedResult(committedResultFile);

        return stop.Reason switch
        {
            WorkerStopReason.SpawnFailed =>
                new TtsFailedException($"Could not start the Edge worker: {stop.Detail}", TtsFailureKind.SpawnFailed),
            WorkerStopReason.JobAssignmentFailed =>
                new TtsFailedException($"Could not assign the Edge worker to its job: {stop.Detail}", TtsFailureKind.JobAssignmentFailed),
            WorkerStopReason.HandshakeTimeout or WorkerStopReason.HandshakeStdoutClosed =>
                new TtsFailedException($"Edge worker handshake failed: {stop.Detail}. {stop.StdErrTail}", TtsFailureKind.PrematureEof),
            WorkerStopReason.HandshakeErrorEvent or WorkerStopReason.WorkerErrorEvent =>
                WorkerReported(stop),
            WorkerStopReason.HandshakeUnexpectedEvent =>
                new TtsFailedException($"Edge worker handshake failed: {stop.Detail}. {stop.StdErrTail}", TtsFailureKind.MalformedResponse),
            WorkerStopReason.MalformedLine =>
                new TtsFailedException($"Malformed Edge worker response: '{stop.Detail}'. {stop.StdErrTail}", TtsFailureKind.MalformedResponse),
            WorkerStopReason.ProtocolMismatch =>
                new TtsFailedException(
                    $"Edge worker protocol version mismatch: worker speaks {stop.SpokenProtocol}, application expects {EdgeProtocol.Version}. {stop.StdErrTail}",
                    TtsFailureKind.VersionMismatch),
            WorkerStopReason.CorrelationMismatch =>
                new TtsFailedException(
                    $"Edge worker correlation mismatch: done carried id '{stop.DoneCorrelationId ?? "(none)"}' for request '{correlationId}'. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.SecondHandshake =>
                new TtsFailedException($"Edge worker sent a second handshake. {stop.StdErrTail}", TtsFailureKind.MalformedResponse),
            WorkerStopReason.UnknownEvent =>
                new TtsFailedException($"Edge worker sent an unknown event: '{stop.Detail}'. {stop.StdErrTail}", TtsFailureKind.MalformedResponse),
            WorkerStopReason.StdoutClosedBeforeDone =>
                new TtsFailedException(
                    "Edge worker closed stdout before completing"
                    + (stop.WorkerHadExited && stop.ShowExitCode ? $" (exit code {stop.ExitCode})" : "")
                    + $". {stop.StdErrTail}",
                    TtsFailureKind.PrematureEof),
            WorkerStopReason.TotalTimeoutExceeded =>
                new TtsFailedException(
                    $"Edge operation exceeded its time budget of {stop.TimeBudget}. {stop.StdErrTail}",
                    TtsFailureKind.WorkerExited),
            WorkerStopReason.WorkerCancelledEvent or WorkerStopReason.ClientCancel =>
                Cancelled(stop.StdErrTail, cancellation),
            WorkerStopReason.NoExitAfterDone =>
                new TtsFailedException($"Edge worker did not exit after reporting completion. {stop.StdErrTail}", TtsFailureKind.WorkerExited),
            WorkerStopReason.ExitCodeAfterDone =>
                new TtsFailedException($"Edge worker exited with code {stop.ExitCode} after reporting completion. {stop.StdErrTail}", TtsFailureKind.WorkerExited),
            WorkerStopReason.MissingResultFile =>
                new TtsFailedException(
                    $"Edge worker reported completion but wrote no output file: {stop.Detail}. {stop.StdErrTail}",
                    TtsFailureKind.WorkerReported),
            _ => throw new ArgumentOutOfRangeException(nameof(stop), stop.Reason, "unknown worker stop reason"),
        };
    }

    /// <summary>Renders a worker error event (handshake or mid-run) as the typed TTS failure it
    /// always was: the category chooses the prefix and the failure category, the worker's native
    /// reason stays the message body, and an unknown category stays unnamed.</summary>
    private static TtsFailedException WorkerReported(WorkerClientStopException stop)
    {
        string? category = stop.RawEventLine is null ? null : EdgeProtocol.Parse(stop.RawEventLine)?.Category;
        return category switch
        {
            EdgeProtocol.CategoryProviderUnavailable => new TtsFailedException(
                $"Edge provider unavailable: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable),
            EdgeProtocol.CategoryVoiceUnusable => new TtsFailedException(
                $"Edge voice unusable: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable),
            EdgeProtocol.CategoryInvalidRequest => new TtsFailedException(
                $"Edge request invalid: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest),
            EdgeProtocol.CategorySynthesis => new TtsFailedException(
                $"Edge synthesis failed: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis),
            EdgeProtocol.CategoryLocalOutput => new TtsFailedException(
                $"Edge local output failed: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.LocalOutput),
            _ => new TtsFailedException(
                $"Edge worker reported an unnamed failure: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported),
        };
    }

    private static OperationCanceledException Cancelled(string stderrTail, CancellationToken cancellation) =>
        new($"Edge synthesis was cancelled; no output was committed. {stderrTail}", cancellation);
}
