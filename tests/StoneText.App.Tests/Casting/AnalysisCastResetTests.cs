using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The cast reset a successful analysis applies at the public BookWorkflow seam: the cast lands at
/// round 0 with a manual assignment made before the analysis intact, and readiness still judges
/// the manual voice against the catalog. A failed analysis leaves the cast exactly as it was.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class AnalysisCastResetTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static string BookEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.Chapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.Chapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "book.epub");
    }

    private static CastRole NarratorOf(BookWorkflow workflow) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);

    [Fact]
    public void A_successful_analysis_keeps_the_manual_narrator_and_lands_at_round_zero()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cast-reset");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (job, cancellation, progress) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);
        CastRole narrator = NarratorOf(workflow);
        workflow.AssignVoice(narrator, Aria);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(0, cast.Round);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), cast.StateOf(narrator)?.Assignment);
        Assert.DoesNotContain(cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.Contains(cast.Roles, role => role.Kind == CastRoleKind.Character && role.DisplayName == "Tom");
    }

    [Fact]
    public void A_failed_analysis_leaves_the_manual_assignment_and_the_round_as_they_were()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cast-reset-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "66666666-6666-6666-6666-666666666666",
            (job, cancellation, progress) => throw new AnalysisFailedException(
                "Scripted worker failure.", AnalysisFailureKind.WorkerReported));
        workflow.Import(BookEpub(caseDirectory));
        CastRole narrator = NarratorOf(workflow);
        workflow.AssignVoice(narrator, Aria);
        int roundBefore = workflow.ReadSnapshot().Cast.Round;
        CastAssignment? assignmentBefore = workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment;

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Null(workflow.ReadSnapshot().Analysis);
        Assert.Equal(roundBefore, cast.Round);
        Assert.Equal(assignmentBefore, cast.StateOf(narrator)?.Assignment);
    }
}
