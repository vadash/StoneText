using StoneText.App.ProcessControl;

namespace StoneText.App.Analysis;

/// <summary>
/// The production analysis run: takes the resolved bundle assets, validates them, starts exactly
/// one bundled BookNLP worker inside a fresh kill-on-close job, speaks the protocol, and normalizes
/// the worker's result. The worker has exited by the time this returns; the job handle dies with
/// the run so nothing outlives it.
/// </summary>
public sealed class BookNlpAnalyzer(WorkerAssetPaths assets)
{
    public AnalysisResult Analyze(
        AnalysisJob job,
        CancellationToken cancellation,
        IProgress<WorkerProtocol.AnalysisProgress>? progress = null,
        Action<int>? workerStarted = null)
    {
        WorkerAssets.Validate(assets);
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        WorkerRunOutcome outcome = client.Run(new WorkerRunOptions
        {
            PythonExecutable = assets.PythonExecutable,
            WorkerScript = assets.WorkerScript,
            WorkingDirectory = assets.AppDirectory,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = job.OutputDirectory,
            ResultFile = job.ResultFile,
            ModelsRoot = Path.Combine(assets.AppDirectory, "models"),
            Progress = progress is null ? null : (percent, stage) => progress.Report(new WorkerProtocol.AnalysisProgress(percent, stage)),
            ProcessStarted = workerStarted,
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }
}
