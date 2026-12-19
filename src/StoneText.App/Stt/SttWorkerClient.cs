using StoneText.App.ProcessControl;
using StoneText.App.WorkerClient;

namespace StoneText.App.Stt;

/// <summary>One STT worker run: the shared worker launch facts plus the single request line with
/// its client-issued correlation id and the four deadlines.</summary>
public sealed record SttWorkerRunOptions : WorkerLaunchOptions
{
    /// <summary>The one request this one-shot worker serves; the correlation id inside it must
    /// equal <see cref="CorrelationId"/>.</summary>
    public required string RequestLine { get; init; }

    public required string CorrelationId { get; init; }

    public required TimeSpan HandshakeTimeout { get; init; }

    public required TimeSpan TotalTimeout { get; init; }

    public required TimeSpan ExitTimeout { get; init; }

    public required TimeSpan CancelGracePeriod { get; init; }
}

/// <summary>One transcribe-only outcome: the transcript text, the measured audio duration, the
/// device that ran it, and the ordered words the worker returned.</summary>
public sealed record SttTranscribeOnlyResult(
    string Transcript,
    double DurationSeconds,
    string Device,
    IReadOnlyList<SttProtocol.SttWord> Words);

public sealed record SttWorkerOutcome : WorkerRunOutcome<SttProtocol.SttWorkerEvent>
{
    public SttWorkerOutcome(string correlationId, SttProtocol.SttWorkerEvent doneEvent, IReadOnlyList<SttProtocol.SttWord> words, IReadOnlyList<string> stderrTail)
        : base(correlationId, doneEvent, stderrTail)
    {
        Words = words;
    }

    public IReadOnlyList<SttProtocol.SttWord> Words { get; }
}

/// <summary>
/// The STT adapter on the shared worker-client protocol machine: it supplies the STT cancel
/// line, hands the worker's own done line back as the protocol event with its decoded words,
/// translates the machine's neutral stops into the exact STT failures this client throws (same
/// kinds, same STT failure categories, same wording), and runs the worker on a real process
/// transport inside the caller's kill-on-close job. Cancellation is its own outcome, thrown as
/// <see cref="OperationCanceledException"/>; a transcription commits no file.
/// </summary>
public sealed class SttWorkerClient : IDisposable
{
    private readonly WorkerClientMachine _machine;
    private readonly IWorkerTransport _transport;
    private ResidentWorkerClient? _transcribeOnlySession;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public SttWorkerClient(JobObject job) : this(new ProcessWorkerTransport(job, ChildLaunchAttributes.Low)) { }

    internal SttWorkerClient(IWorkerTransport transport)
    {
        _transport = transport;
        _machine = new WorkerClientMachine(transport);
    }

    /// <summary>
    /// Transcribes one audio file through the resident transcribe-only session: faster-whisper
    /// alone, with no diarization, and the loaded model cached in the worker process across
    /// requests. The first call opens the session from the options' launch facts; later calls
    /// reuse it, so a batch of chunks pays the model load once. Disposing this client stops the
    /// worker. Failures are the same typed STT failures <see cref="Run"/> throws.
    /// </summary>
    public async Task<SttTranscribeOnlyResult> TranscribeOnlyAsync(
        SttWorkerRunOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(options);
        return await Task.Run(() =>
        {
            ResidentWorkerClient session = _transcribeOnlySession ??= new ResidentWorkerClient(
                _transport,
                options,
                SttProtocol.Version,
                options.HandshakeTimeout,
                options.TotalTimeout);
            CurrentWorkerProcessId = session.CurrentProcessId;
            WorkerClientDone done;
            try
            {
                done = session.Send(
                    options.RequestLine,
                    options.CorrelationId,
                    committedResultFile: null,
                    cancellation,
                    cancelLine: JsonCancel(options.CorrelationId),
                    cancelGracePeriod: options.CancelGracePeriod);
            }
            catch (WorkerClientStopException stop)
            {
                throw Translate(stop, options, cancellation);
            }
            CurrentWorkerProcessId = session.CurrentProcessId;
            SttProtocol.SttWorkerEvent? parsed = SttProtocol.Parse(done.DoneLine);
            if (parsed?.Transcript is null || parsed.DurationSeconds is null)
            {
                throw new SttFailedException(
                    $"STT worker reported completion without a transcript and duration. {Tail(done.StdErrTail)}",
                    SttFailureKind.MalformedResponse);
            }
            IReadOnlyList<SttProtocol.SttWord> words =
                parsed.Words is { ValueKind: System.Text.Json.JsonValueKind.Array }
                    ? parsed.DecodedWords()
                    : [];
            return new SttTranscribeOnlyResult(
                parsed.Transcript, parsed.DurationSeconds.Value, parsed.Device ?? "", words);
        }, CancellationToken.None).ConfigureAwait(false);
    }

    public void Dispose() => _transcribeOnlySession?.Dispose();

    public SttWorkerOutcome Run(SttWorkerRunOptions options, CancellationToken cancellation)
    {
        WorkerClientDone done;
        try
        {
            done = _machine.Run(WorkerClientLaunch.Run(
                options,
                SttProtocol.Version,
                requestLine: options.RequestLine,
                cancelLine: JsonCancel(options.CorrelationId),
                correlationId: options.CorrelationId,
                committedResultFile: null,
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
            throw Translate(stop, options, cancellation);
        }

        SttProtocol.SttWorkerEvent doneEvent;
        try
        {
            doneEvent = SttProtocol.ParseDone(done.DoneLine);
        }
        catch (SttFailedException failure)
        {
            throw new SttFailedException(
                $"STT worker reported completion without usable words: {failure.Message}. {Tail(done.StdErrTail)}",
                SttFailureKind.MalformedResponse);
        }
        return new SttWorkerOutcome(
            done.CorrelationId,
            doneEvent,
            doneEvent.DecodedWords(),
            done.StdErrTail);
    }

    /// <summary>Renders the machine's neutral stops as the exact STT failures this client
    /// throws: same kinds, same categories, same wording, same stderr tails.</summary>
    private static Exception Translate(WorkerClientStopException stop, SttWorkerRunOptions options, CancellationToken cancellation)
    {
        return stop.Reason switch
        {
            WorkerStopReason.SpawnFailed =>
                new SttFailedException($"Could not start the STT worker: {stop.Detail}", SttFailureKind.SpawnFailed),
            WorkerStopReason.JobAssignmentFailed =>
                new SttFailedException($"Could not assign the STT worker to its job: {stop.Detail}", SttFailureKind.JobAssignmentFailed),
            WorkerStopReason.HandshakeTimeout or WorkerStopReason.HandshakeStdoutClosed =>
                new SttFailedException($"STT worker handshake failed: {stop.Detail}. {stop.StdErrTail}", SttFailureKind.PrematureEof),
            WorkerStopReason.HandshakeErrorEvent or WorkerStopReason.WorkerErrorEvent =>
                WorkerReported(stop),
            WorkerStopReason.HandshakeUnexpectedEvent =>
                new SttFailedException($"STT worker handshake failed: {stop.Detail}. {stop.StdErrTail}", SttFailureKind.MalformedResponse),
            WorkerStopReason.MalformedLine =>
                new SttFailedException($"Malformed STT worker response: '{stop.Detail}'. {stop.StdErrTail}", SttFailureKind.MalformedResponse),
            WorkerStopReason.ProtocolMismatch =>
                new SttFailedException(
                    $"STT worker protocol version mismatch: worker speaks {stop.SpokenProtocol}, application expects {SttProtocol.Version}. {stop.StdErrTail}",
                    SttFailureKind.VersionMismatch),
            WorkerStopReason.CorrelationMismatch =>
                new SttFailedException(
                    $"STT worker correlation mismatch: done carried id '{stop.DoneCorrelationId ?? "(none)"}' for request '{options.CorrelationId}'. {stop.StdErrTail}",
                    SttFailureKind.MalformedResponse),
            WorkerStopReason.SecondHandshake =>
                new SttFailedException($"STT worker sent a second handshake. {stop.StdErrTail}", SttFailureKind.MalformedResponse),
            WorkerStopReason.UnknownEvent =>
                new SttFailedException($"STT worker sent an unknown event: '{stop.Detail}'. {stop.StdErrTail}", SttFailureKind.MalformedResponse),
            WorkerStopReason.StdoutClosedBeforeDone =>
                new SttFailedException(
                    "STT worker closed stdout before completing"
                    + (stop.WorkerHadExited && stop.ShowExitCode ? $" (exit code {stop.ExitCode})" : "")
                    + $". {stop.StdErrTail}",
                    SttFailureKind.PrematureEof),
            WorkerStopReason.TotalTimeoutExceeded =>
                new SttFailedException(
                    $"STT operation exceeded its time budget of {stop.TimeBudget}. {stop.StdErrTail}",
                    SttFailureKind.WorkerExited),
            WorkerStopReason.WorkerCancelledEvent or WorkerStopReason.ClientCancel =>
                Cancelled(stop.StdErrTail, cancellation),
            WorkerStopReason.NoExitAfterDone =>
                new SttFailedException($"STT worker did not exit after reporting completion. {stop.StdErrTail}", SttFailureKind.WorkerExited),
            WorkerStopReason.ExitCodeAfterDone =>
                new SttFailedException($"STT worker exited with code {stop.ExitCode} after reporting completion. {stop.StdErrTail}", SttFailureKind.WorkerExited),
            WorkerStopReason.MissingResultFile =>
                new SttFailedException(
                    $"STT worker reported completion but wrote no output file: {stop.Detail}. {stop.StdErrTail}",
                    SttFailureKind.WorkerReported),
            _ => throw new ArgumentOutOfRangeException(nameof(stop), stop.Reason, "unknown worker stop reason"),
        };
    }

    /// <summary>Renders a worker error event (handshake or mid-run) as the typed STT failure it
    /// is: the category chooses the prefix and the failure category, the worker's native reason
    /// stays the message body, and an unknown category stays unnamed.</summary>
    private static SttFailedException WorkerReported(WorkerClientStopException stop)
    {
        string? category = stop.RawEventLine is null ? null : SttProtocol.Parse(stop.RawEventLine)?.Category;
        return category switch
        {
            SttProtocol.CategoryAudioUnreadable => new SttFailedException(
                $"STT audio unreadable: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported, SttFailureCategory.AudioUnreadable),
            SttProtocol.CategoryInvalidRequest => new SttFailedException(
                $"STT request invalid: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported, SttFailureCategory.InvalidRequest),
            SttProtocol.CategoryEngineUnavailable => new SttFailedException(
                $"STT engine unavailable: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported, SttFailureCategory.EngineUnavailable),
            SttProtocol.CategoryTranscriptionFailed => new SttFailedException(
                $"STT transcription failed: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported, SttFailureCategory.TranscriptionFailed),
            SttProtocol.CategoryLocalOutput => new SttFailedException(
                $"STT local output failed: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported, SttFailureCategory.LocalOutput),
            _ => new SttFailedException(
                $"STT worker reported an unnamed failure: {stop.Detail}. {stop.StdErrTail}",
                SttFailureKind.WorkerReported),
        };
    }

    private static string JsonCancel(string correlationId) =>
        System.Text.Json.JsonSerializer.Serialize(new { protocol = SttProtocol.Version, id = correlationId, op = "cancel" });

    private static OperationCanceledException Cancelled(string stderrTail, CancellationToken cancellation) =>
        new($"STT transcription was cancelled; nothing was returned. {stderrTail}", cancellation);

    private static string Tail(IReadOnlyList<string> stderrTail) =>
        stderrTail.Count == 0 ? "Worker stderr was empty." :
        "Worker stderr tail: " + string.Join(" | ", stderrTail.TakeLast(5));
}
