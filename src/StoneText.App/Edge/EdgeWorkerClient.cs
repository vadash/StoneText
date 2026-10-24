using StoneText.App.ProcessControl;
using StoneText.App.WorkerClient;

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

    public EdgeWorkerClient(JobObject job) : this(new ProcessWorkerTransport(job)) { }

    internal EdgeWorkerClient(IWorkerTransport transport) => _machine = new WorkerClientMachine(transport);

    public EdgeWorkerOutcome Run(EdgeWorkerRunOptions options, CancellationToken cancellation)
    {
        WorkerClientDone done;
        try
        {
            done = _machine.Run(new WorkerClientRun
            {
                Executable = options.PythonExecutable,
                // -I: isolated mode on top of the bundle's ._pth — no user site, no PYTHONPATH,
                // no PYTHONHOME, no ambient machine state reaches the worker even if a ._pth
                // line is later edited wrong.
                Arguments = $"-I -X utf8 \"{options.WorkerScript}\" {options.WorkerArguments}".TrimEnd(),
                WorkingDirectory = options.WorkingDirectory,
                EnvironmentOverrides = options.ChildEnvironment,
                RequestLine = options.RequestLine,
                CancelLine = EdgeProtocol.CancelRequest(options.CorrelationId),
                CorrelationId = options.CorrelationId,
                ExpectedProtocol = EdgeProtocol.Version,
                CommittedResultFile = options.CommittedResultFile,
                HandshakeTimeout = options.HandshakeTimeout,
                TotalTimeout = options.TotalTimeout,
                ExitTimeout = options.ExitTimeout,
                CancelGracePeriod = options.CancelGracePeriod,
                ProcessStarted = pid => CurrentWorkerProcessId = pid,
            }, cancellation);
        }
        catch (WorkerClientStopException stop)
        {
            throw Translate(stop, options, cancellation);
        }

        return new EdgeWorkerOutcome(
            done.CorrelationId,
            EdgeProtocol.Parse(done.DoneLine)!,
            done.StdErrTail);
    }

    /// <summary>Renders the machine's neutral stops as the exact Edge failures this client has
    /// always thrown: same kinds, same categories, same wording, same stderr tails.</summary>
    private static Exception Translate(WorkerClientStopException stop, EdgeWorkerRunOptions options, CancellationToken cancellation)
    {
        // The machine discards a raced commit only on its own client-cancel path; a worker that
        // cancels itself mid-run keeps the same no-committed-state promise here.
        if (stop.Reason == WorkerStopReason.WorkerCancelledEvent)
            DiscardCommittedResult(options.CommittedResultFile);

        return stop.Reason switch
        {
            WorkerStopReason.SpawnFailed =>
                new EdgeFailedException($"Could not start the Edge worker: {stop.Detail}", EdgeFailureKind.SpawnFailed),
            WorkerStopReason.JobAssignmentFailed =>
                new EdgeFailedException($"Could not assign the Edge worker to its job: {stop.Detail}", EdgeFailureKind.JobAssignmentFailed),
            WorkerStopReason.HandshakeTimeout or WorkerStopReason.HandshakeStdoutClosed =>
                new EdgeFailedException($"Edge worker handshake failed: {stop.Detail}. {stop.StdErrTail}", EdgeFailureKind.PrematureEof),
            WorkerStopReason.HandshakeErrorEvent or WorkerStopReason.WorkerErrorEvent =>
                WorkerReported(stop),
            WorkerStopReason.HandshakeUnexpectedEvent =>
                new EdgeFailedException($"Edge worker handshake failed: {stop.Detail}. {stop.StdErrTail}", EdgeFailureKind.MalformedResponse),
            WorkerStopReason.MalformedLine =>
                new EdgeFailedException($"Malformed Edge worker response: '{stop.Detail}'. {stop.StdErrTail}", EdgeFailureKind.MalformedResponse),
            WorkerStopReason.ProtocolMismatch =>
                new EdgeFailedException(
                    $"Edge worker protocol version mismatch: worker speaks {stop.SpokenProtocol}, application expects {EdgeProtocol.Version}. {stop.StdErrTail}",
                    EdgeFailureKind.VersionMismatch),
            WorkerStopReason.CorrelationMismatch =>
                new EdgeFailedException(
                    $"Edge worker correlation mismatch: done carried id '{stop.DoneCorrelationId ?? "(none)"}' for request '{options.CorrelationId}'. {stop.StdErrTail}",
                    EdgeFailureKind.MalformedResponse),
            WorkerStopReason.SecondHandshake =>
                new EdgeFailedException($"Edge worker sent a second handshake. {stop.StdErrTail}", EdgeFailureKind.MalformedResponse),
            WorkerStopReason.UnknownEvent =>
                new EdgeFailedException($"Edge worker sent an unknown event: '{stop.Detail}'. {stop.StdErrTail}", EdgeFailureKind.MalformedResponse),
            WorkerStopReason.StdoutClosedBeforeDone =>
                new EdgeFailedException(
                    "Edge worker closed stdout before completing"
                    + (stop.WorkerHadExited && stop.ShowExitCode ? $" (exit code {stop.ExitCode})" : "")
                    + $". {stop.StdErrTail}",
                    EdgeFailureKind.PrematureEof),
            WorkerStopReason.TotalTimeoutExceeded =>
                new EdgeFailedException(
                    $"Edge operation exceeded its time budget of {stop.TimeBudget}. {stop.StdErrTail}",
                    EdgeFailureKind.WorkerExited),
            WorkerStopReason.WorkerCancelledEvent or WorkerStopReason.ClientCancel =>
                Cancelled(cancellation, stop.StdErrTail),
            WorkerStopReason.NoExitAfterDone =>
                new EdgeFailedException($"Edge worker did not exit after reporting completion. {stop.StdErrTail}", EdgeFailureKind.WorkerExited),
            WorkerStopReason.ExitCodeAfterDone =>
                new EdgeFailedException($"Edge worker exited with code {stop.ExitCode} after reporting completion. {stop.StdErrTail}", EdgeFailureKind.WorkerExited),
            WorkerStopReason.MissingResultFile =>
                new EdgeFailedException(
                    $"Edge worker reported completion but wrote no output file: {stop.Detail}. {stop.StdErrTail}",
                    EdgeFailureKind.WorkerReported),
            _ => throw new ArgumentOutOfRangeException(nameof(stop), stop.Reason, "unknown worker stop reason"),
        };
    }

    /// <summary>Renders a worker error event (handshake or mid-run) as the typed TTS failure it
    /// always was: the category chooses the prefix and the failure category, the worker's native
    /// reason stays the message body, and an unknown category stays unnamed.</summary>
    private static EdgeFailedException WorkerReported(WorkerClientStopException stop)
    {
        string? category = stop.RawEventLine is null ? null : EdgeProtocol.Parse(stop.RawEventLine)?.Category;
        return category switch
        {
            EdgeProtocol.CategoryProviderUnavailable => new EdgeFailedException(
                $"Edge provider unavailable: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable),
            EdgeProtocol.CategoryVoiceUnusable => new EdgeFailedException(
                $"Edge voice unusable: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable),
            EdgeProtocol.CategoryInvalidRequest => new EdgeFailedException(
                $"Edge request invalid: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest),
            EdgeProtocol.CategorySynthesis => new EdgeFailedException(
                $"Edge synthesis failed: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.Synthesis),
            EdgeProtocol.CategoryLocalOutput => new EdgeFailedException(
                $"Edge local output failed: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.LocalOutput),
            _ => new EdgeFailedException(
                $"Edge worker reported an unnamed failure: {stop.Detail}. {stop.StdErrTail}",
                EdgeFailureKind.WorkerReported),
        };
    }

    private static OperationCanceledException Cancelled(CancellationToken cancellation, string stderrTail) =>
        new($"Edge synthesis was cancelled; no output was committed. {stderrTail}", cancellation);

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
}
