using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Analysis behavior at the public BookWorkflow seam on deterministic fixtures, holding the
/// shared fixture book and worker stubs every part builds on.
/// </summary>
[Collection("WorkerProcesses")]
public sealed partial class AnalysisWorkflowTests
{
    private static readonly string[] ChapterHrefs = ["Text/ch01.xhtml", "Text/ch02.xhtml"];

    private static int _sequence;

    private static string AttributionEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/cover.xhtml", "Cover art only, no dialogue here.")
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.Chapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.Chapter2Body)
            .SetSpineOrder("Text/cover.xhtml", "Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "attribution.epub");
    }

    private static BookWorkflow NewWorkflow(string dataRoot)
    {
        string identity = Interlocked.Increment(ref _sequence).ToString("D32");
        return new(dataRoot, () => identity, FixtureAnalyze);
    }

    /// <summary>
    /// The production seam with the bundled worker swapped for the deterministic attribution
    /// fixture worker: same client, same protocol, canned BookNLP output, no big model.
    /// </summary>
    private static AnalysisResult FixtureAnalyze(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress) =>
        FixtureAnalyzeFrom("booknlp_output", job, cancellation, progress);

    private static AnalysisResult FixtureAnalyzeFrom(
        string cannedDirectory, AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", cannedDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Import!.Chapters.Single(chapter => chapter.SpineIndex == 0), false);
        workflow.Analyze();
        return workflow;
    }
}
