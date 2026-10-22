using StoneText.App.ProcessControl;

namespace StoneText.App.Analysis;

/// <summary>
/// The production analysis run: resolves and validates the bundle assets, starts exactly one
/// bundled BookNLP worker inside a fresh kill-on-close job, speaks the protocol, and normalizes
/// the worker's result. The worker has exited by the time this returns; the job handle dies with
/// the run so nothing outlives it.
/// </summary>
public sealed class BookNlpAnalyzer(string appDirectory)
{
    public AnalysisResult Analyze(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress = null)
    {
        WorkerAssetPaths assets = WorkerAssets.Resolve(appDirectory);
        WorkerAssets.Validate(assets);
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        WorkerRunOutcome outcome = client.Run(new WorkerRunOptions
        {
            PythonExecutable = assets.PythonExecutable,
            WorkerScript = assets.WorkerScript,
            WorkingDirectory = appDirectory,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = job.OutputDirectory,
            ResultFile = job.ResultFile,
            ModelsRoot = Path.Combine(appDirectory, "models"),
            Progress = progress is null ? null : (percent, stage) => progress.Report(new WorkerProtocol.AnalysisProgress(percent, stage)),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }
}
