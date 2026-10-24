using StoneText.App.ProcessControl;
using StoneText.App.WorkerClient;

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

    public TimeSpan HandshakeTimeout { get; init; } = WorkerClientRun.DefaultHandshakeTimeout;

    public TimeSpan TotalTimeout { get; init; } = WorkerClientRun.DefaultTotalTimeout;

    public TimeSpan ExitTimeout { get; init; } = WorkerClientRun.DefaultExitTimeout;

    public TimeSpan CancelGracePeriod { get; init; } = WorkerClientRun.DefaultCancelGracePeriod;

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
/// The BookNLP adapter on the shared worker-client protocol machine: it supplies the analyze and
/// cancel request lines, forwards progress, translates the machine's neutral stops into the
/// analysis failure kinds with the messages this client has always thrown, and runs the worker
/// on a real process transport inside the caller's kill-on-close job. The worker must have exited
/// before a completed run returns its result.
/// </summary>
public sealed class BookNlpWorkerClient
{
    private readonly WorkerClientMachine _machine;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public BookNlpWorkerClient(JobObject job) : this(new ProcessWorkerTransport(job)) { }

    internal BookNlpWorkerClient(IWorkerTransport transport) => _machine = new WorkerClientMachine(transport);

    public WorkerRunOutcome Run(WorkerRunOptions options, CancellationToken cancellation)
    {
        string correlationId = Guid.NewGuid().ToString("D");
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
                RequestLine = WorkerProtocol.AnalyzeRequest(
                    correlationId, options.InputFile, options.OutputDirectory, options.ResultFile, options.ModelsRoot),
                CancelLine = WorkerProtocol.CancelRequest(correlationId),
                CorrelationId = correlationId,
                ExpectedProtocol = WorkerProtocol.Version,
                CommittedResultFile = options.ResultFile,
                HandshakeTimeout = options.HandshakeTimeout,
                TotalTimeout = options.TotalTimeout,
                ExitTimeout = options.ExitTimeout,
                CancelGracePeriod = options.CancelGracePeriod,
                Progress = options.Progress,
                ProcessStarted = pid => CurrentWorkerProcessId = pid,
            }, cancellation);
        }
        catch (WorkerClientStopException stop)
        {
            throw Translate(stop, correlationId);
        }

        return new WorkerRunOutcome
        {
            CorrelationId = done.CorrelationId,
            DoneEvent = new WorkerProtocol.WorkerEvent(
                done.DoneEvent.Protocol,
                done.DoneEvent.Id,
                done.DoneEvent.Event,
                done.DoneEvent.Message,
                done.DoneEvent.Result,
                done.DoneEvent.Measurements,
                done.DoneEvent.Percent,
                done.DoneEvent.Stage),
            StdErrTail = done.StdErrTail,
        };
    }

    /// <summary>Renders the machine's neutral stops as the exact analysis failures this client has
    /// always thrown: same kinds, same wording, same stderr tails.</summary>
    private static AnalysisFailedException Translate(WorkerClientStopException stop, string correlationId) =>
        stop.Reason switch
        {
            WorkerStopReason.SpawnFailed =>
                new($"Could not start the BookNLP worker: {stop.Detail}", AnalysisFailureKind.SpawnFailed),
            WorkerStopReason.JobAssignmentFailed =>
                new($"Could not assign the BookNLP worker to its job: {stop.Detail}", AnalysisFailureKind.JobAssignmentFailed),
            WorkerStopReason.HandshakeTimeout or WorkerStopReason.HandshakeStdoutClosed =>
                new($"Worker handshake failed: {stop.Detail}. {stop.StdErrTail}", AnalysisFailureKind.PrematureEof),
            WorkerStopReason.HandshakeErrorEvent =>
                new($"Worker handshake failed: worker reported {stop.Detail}. {stop.StdErrTail}", AnalysisFailureKind.WorkerReported),
            WorkerStopReason.HandshakeUnexpectedEvent =>
                new($"Worker handshake failed: {stop.Detail}. {stop.StdErrTail}", AnalysisFailureKind.MalformedResponse),
            WorkerStopReason.MalformedLine =>
                new($"Malformed worker response: '{stop.Detail}'. {stop.StdErrTail}", AnalysisFailureKind.MalformedResponse),
            WorkerStopReason.ProtocolMismatch =>
                new(
                    $"Worker protocol version mismatch: worker speaks {stop.SpokenProtocol}, application expects {WorkerProtocol.Version}. {stop.StdErrTail}",
                    AnalysisFailureKind.VersionMismatch),
            WorkerStopReason.CorrelationMismatch =>
                new(
                    $"Worker correlation mismatch: done carried id '{stop.DoneCorrelationId ?? "(none)"}' for request '{correlationId}'. {stop.StdErrTail}",
                    AnalysisFailureKind.MalformedResponse),
            WorkerStopReason.SecondHandshake =>
                new($"Worker sent a second handshake. {stop.StdErrTail}", AnalysisFailureKind.MalformedResponse),
            WorkerStopReason.UnknownEvent =>
                new($"Worker sent an unknown event: '{stop.Detail}'. {stop.StdErrTail}", AnalysisFailureKind.MalformedResponse),
            WorkerStopReason.StdoutClosedBeforeDone =>
                new(
                    "Worker closed stdout before completing"
                    + (stop.WorkerHadExited && stop.ShowExitCode ? $" (exit code {stop.ExitCode})" : "")
                    + $". {stop.StdErrTail}",
                    AnalysisFailureKind.PrematureEof),
            WorkerStopReason.WorkerErrorEvent =>
                new($"Worker reported an analysis failure: {stop.Detail}. {stop.StdErrTail}", AnalysisFailureKind.WorkerReported),
            WorkerStopReason.TotalTimeoutExceeded =>
                new($"Analysis exceeded its time budget of {stop.TimeBudget}. {stop.StdErrTail}", AnalysisFailureKind.WorkerExited),
            WorkerStopReason.WorkerCancelledEvent or WorkerStopReason.ClientCancel =>
                new($"Analysis was cancelled; no result was committed. {stop.StdErrTail}", AnalysisFailureKind.Cancelled),
            WorkerStopReason.NoExitAfterDone =>
                new($"Worker did not exit after reporting completion. {stop.StdErrTail}", AnalysisFailureKind.WorkerExited),
            WorkerStopReason.ExitCodeAfterDone =>
                new($"Worker exited with code {stop.ExitCode} after reporting completion. {stop.StdErrTail}", AnalysisFailureKind.WorkerExited),
            WorkerStopReason.MissingResultFile =>
                new(
                    $"Worker reported completion but wrote no result file: {stop.Detail}. {stop.StdErrTail}",
                    AnalysisFailureKind.WorkerReported),
            _ => throw new ArgumentOutOfRangeException(nameof(stop), stop.Reason, "unknown worker stop reason"),
        };
}
