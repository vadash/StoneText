using System.Text.Json;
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
[Trait("Tier", "Integration")]
public sealed partial class AnalysisWorkflowTests
{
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
        return BookWorkflowFixture.Open(dataRoot, () => identity,
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            importerFactory: AnalysisFixtures.StandardImporter());
    }

    [Fact]
    public void The_analysis_run_reports_the_worker_process_id_when_the_child_starts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-worker-pid");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        int reported = 0;
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "22222222-2222-2222-2222-222222222222",
            (job, cancellation, progress, workerStarted) =>
                AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress, workerStarted));
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);

        workflow.Analyze(workerStarted: pid => reported = pid);

        Assert.NotEqual(0, reported);
    }

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        workflow.Analyze();
        return workflow;
    }
}
