using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Workflow;

/// <summary>
/// The book state snapshot cache at the workflow seam: one cached read cannot go stale after any
/// book, cast, catalog, or run-scope change, and ChapterOf resolves the same chapter values the
/// snapshot publishes.
/// </summary>
public sealed class BookSnapshotCacheTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    [Fact]
    public void Snapshot_publishes_a_chapter_toggle_and_ChapterOf_resolves_the_live_chapter()
    {
        BookWorkflow workflow = ImportedWorkflow("snapshot-cache-inclusion");
        BookSnapshot before = workflow.ReadSnapshot();
        string conversionId = before.Import!.ConversionId;
        ChapterInclusion chapter = before.Chapters[0];
        Assert.True(chapter.Included);
        Assert.True(before.ChapterOf(conversionId, chapter.SpinePosition)?.Included);

        workflow.SetChapterIncluded(chapter, false);

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.False(after.Chapters.Single(candidate => candidate.SpinePosition == chapter.SpinePosition).Included);
        ChapterInclusion resolved = Assert.IsType<ChapterInclusion>(after.ChapterOf(conversionId, chapter.SpinePosition));
        Assert.False(resolved.Included);
        Assert.Null(after.ChapterOf("not-a-conversion", chapter.SpinePosition));
        Assert.Null(after.ChapterOf(conversionId, chapter.SpinePosition + 1000));
    }

    [Fact]
    public void Snapshot_publishes_a_manual_voice_assignment()
    {
        BookWorkflow workflow = ImportedWorkflow("snapshot-cache-cast");
        BookSnapshot before = workflow.ReadSnapshot();
        CastRole narrator = before.Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);
        Assert.Null(before.Cast.StateOf(narrator)?.Assignment);

        workflow.AssignVoice(narrator, Aria, CastingChoices.None);

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            after.Cast.StateOf(narrator)?.Assignment);
    }

    [Fact]
    public void Snapshot_publishes_a_catalog_refresh()
    {
        var provider = new ScriptedProvider(
            new TtsCatalogResult(
                [
                    new VoiceCatalogRecord(
                        Aria,
                        BuiltIn: true,
                        "Aria",
                        Description: null,
                        VoiceGender.Female,
                        VoiceAccent.Us,
                        SourceRevision: "fixture-catalog-refresh",
                        Available: true,
                        ProblemReason: null),
                ],
                "fixture-catalog-refresh",
                DateTimeOffset.UnixEpoch),
            (_, _, _) => throw new NotSupportedException("A snapshot test never synthesizes."));
        var providers = new TtsProviderRegistry(provider);
        BookWorkflow workflow = ImportedWorkflow("snapshot-cache-catalog", providers);
        Assert.Null(workflow.ReadSnapshot().Catalog);

        workflow.RefreshCatalog(CancellationToken.None);

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Equal("fixture-catalog-refresh", after.Catalog?.SourceRevision);
        Assert.Equal("fixture-catalog-refresh", after.Cast.Catalog?.SourceRevision);
    }

    [Fact]
    public void Snapshot_publishes_the_claimed_analysis_attempt_when_the_run_is_refused()
    {
        BookWorkflow workflow = ImportedWorkflow("snapshot-cache-analysis-attempt");
        workflow.SetChaptersIncluded(false);
        Assert.False(workflow.ReadSnapshot().AnalysisAttempted);

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        Assert.True(workflow.ReadSnapshot().AnalysisAttempted);
    }

    [Fact]
    public void Snapshot_publishes_the_analysis_run_scope_on_begin_and_dispose()
    {
        BookWorkflow workflow = ImportedWorkflow("snapshot-cache-run");
        Assert.False(workflow.ReadSnapshot().AnalysisInFlight);

        BookState.RunScope run = workflow.BeginAnalysisRun();
        Assert.True(workflow.ReadSnapshot().AnalysisInFlight);
        run.Dispose();

        Assert.False(workflow.ReadSnapshot().AnalysisInFlight);
    }

    private static BookWorkflow ImportedWorkflow(string label, TtsProviderRegistry? providers = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(label);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Chapter one body.")
            .AddChapter("Text/ch02.xhtml", "Chapter two body.")
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "book.epub");
        return BookWorkflowFixture.Imported(epub, dataRoot, providers: providers);
    }
}
