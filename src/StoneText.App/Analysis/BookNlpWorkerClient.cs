using System.Diagnostics;
using Serilog;
using StoneText.App.ProcessControl;
using StoneText.App.WorkerClient;

namespace StoneText.App.Analysis;

/// <summary>One BookNLP analysis run: the shared worker launch facts, the analysis request
/// facts, and the four deadlines, whose defaults are the protocol machine's own.</summary>
public sealed record WorkerRunOptions : WorkerLaunchOptions
{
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

    /// <summary>Optional receiver of the started worker's process id.</summary>
    public Action<int>? ProcessStarted { get; init; }
}

/// <summary>The analysis outcome: the done event, the correlation id it carried, and the
/// drained stderr tail.</summary>
public sealed record WorkerRunOutcome : WorkerRunOutcome<WorkerProtocol.WorkerEvent>
{
    public WorkerRunOutcome(string correlationId, WorkerProtocol.WorkerEvent doneEvent, IReadOnlyList<string> stderrTail)
        : base(correlationId, doneEvent, stderrTail)
    {
    }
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
    private static readonly ILogger Log = Serilog.Log.ForContext<BookNlpWorkerClient>();

    private readonly WorkerClientMachine _machine;

    /// <summary>The started worker's pid, valid once a run has spawned its process.</summary>
    public int CurrentWorkerProcessId { get; private set; }

    public BookNlpWorkerClient(JobObject job) : this(new ProcessWorkerTransport(job, ChildLaunchAttributes.Normal)) { }

    internal BookNlpWorkerClient(IWorkerTransport transport) => _machine = new WorkerClientMachine(transport);

    public WorkerRunOutcome Run(WorkerRunOptions options, CancellationToken cancellation)
    {
        string correlationId = Guid.NewGuid().ToString("D");
        CurrentWorkerProcessId = 0;
        var elapsed = Stopwatch.StartNew();
        bool succeeded = false;
        try
        {
            WorkerClientDone done;
            try
            {
                done = _machine.Run(WorkerClientLaunch.Run(
                    options,
                    WorkerProtocol.Version,
                    requestLine: WorkerProtocol.AnalyzeRequest(
                        correlationId, options.InputFile, options.OutputDirectory, options.ResultFile, options.ModelsRoot),
                    cancelLine: WorkerProtocol.CancelRequest(correlationId),
                    correlationId,
                    committedResultFile: options.ResultFile,
                    progress: options.Progress,
                    processStarted: pid =>
                    {
                        CurrentWorkerProcessId = pid;
                        Log.Information(
                            "BookNLP analysis worker {WorkerEvent}: pid {ProcessId}, script {WorkerScript} in {WorkingDirectory}.",
                            "spawn",
                            pid,
                            options.WorkerScript,
                            options.WorkingDirectory);
                        options.ProcessStarted?.Invoke(pid);
                    }) with
                {
                    HandshakeTimeout = options.HandshakeTimeout,
                    TotalTimeout = options.TotalTimeout,
                    ExitTimeout = options.ExitTimeout,
                    CancelGracePeriod = options.CancelGracePeriod,
                }, cancellation);
            }
            catch (WorkerClientStopException stop)
            {
                throw Translate(stop, correlationId);
            }

            succeeded = true;
            return new WorkerRunOutcome(
                done.CorrelationId,
                new WorkerProtocol.WorkerEvent(
                    done.DoneEvent.Protocol,
                    done.DoneEvent.Id,
                    done.DoneEvent.Event,
                    done.DoneEvent.Message,
                    done.DoneEvent.Result,
                    done.DoneEvent.Measurements,
                    done.DoneEvent.Percent,
                    done.DoneEvent.Stage),
                done.StdErrTail);
        }
        finally
        {
            if (CurrentWorkerProcessId != 0)
            {
                Log.Information(
                    "BookNLP analysis worker {WorkerEvent}: pid {ProcessId}, {Outcome} after {ElapsedMs} ms.",
                    "exit",
                    CurrentWorkerProcessId,
                    succeeded ? "succeeded" : "failed",
                    elapsed.ElapsedMilliseconds);
            }
        }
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
