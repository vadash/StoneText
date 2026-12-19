using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Workflow;

/// <summary>
/// The analysis checkpoint at the public BookWorkflow seam: a successful analysis writes it at
/// commit, and a launch with no conversion recovery restores only its review rows, with the cast
/// still at round zero. The file belongs to the conversion work tree, not to a saved session.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class AnalysisCheckpointTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static string CheckpointEpub(string caseDirectory) =>
        EpubBuilder.Book()
            .AddChapter("Text/cover.xhtml", "Cover art only, no dialogue here.")
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.Chapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.Chapter2Body)
            .SetSpineOrder("Text/cover.xhtml", "Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "checkpoint.epub");

    private static TtsProviderRegistry CastingProviders() => new(
        new ScriptedProvider(
            new TtsCatalogResult(
                [
                    new VoiceCatalogRecord(
                        Aria,
                        BuiltIn: true,
                        "Aria",
                        Description: null,
                        VoiceGender.Female,
                        VoiceAccent.Us,
                        SourceRevision: "revision",
                        Available: true,
                        ProblemReason: null),
                ],
                "revision",
                DateTimeOffset.UnixEpoch),
            (_, _, _) => throw new InvalidOperationException("synthesis is not part of this test")));

    private static BookWorkflow AnalyzedWorkflow(string dataRoot, string epub, TtsProviderRegistry providers)
    {
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            (job, cancellation, progress, _) =>
                AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            importerFactory: AnalysisFixtures.StandardImporter());
        workflow.Import(epub);
        workflow.SetChapterIncluded(
            workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        workflow.Analyze();
        return workflow;
    }

    private static BookWorkflow Reopened(
        string dataRoot, TtsProviderRegistry providers, AnalyzeRun? analyzeRun = null) =>
        BookWorkflowFixture.Open(
            dataRoot,
            analyzeRun: analyzeRun,
            providers: providers,
            importerFactory: AnalysisFixtures.StandardImporter());

    [Fact]
    public void Restart_restores_the_committed_review_rows_and_leaves_the_cast_at_round_zero()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-checkpoint-restore");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = CheckpointEpub(caseDirectory);
        TtsProviderRegistry providers = CastingProviders();
        BookWorkflow workflow = AnalyzedWorkflow(dataRoot, epub, providers);
        AnalysisResult before = workflow.ReadSnapshot().Analysis!;
        Assert.NotEmpty(before.Characters);
        Assert.True(File.Exists(workflow.ReadSnapshot().Import!.Tree.At("analysis", "analysis-checkpoint.json")));

        BookWorkflow reopened = Reopened(dataRoot, providers);

        BookSnapshot restored = reopened.ReadSnapshot();
        Assert.Null(restored.Unfinished);
        AnalysisResult analysis = Assert.IsType<AnalysisResult>(restored.Analysis);
        Assert.Equal(before.Characters.Select(character => character.CharacterId), analysis.Characters.Select(character => character.CharacterId));
        Assert.Equal(before.Characters.Select(character => character.DisplayName), analysis.Characters.Select(character => character.DisplayName));
        Assert.Equal(before.Characters.Select(character => character.PassageCount), analysis.Characters.Select(character => character.PassageCount));
        Assert.Empty(analysis.FailedBlocks);
        Assert.Equal(
            before.Characters.SelectMany(character => character.Spans).ToArray(),
            analysis.Characters.SelectMany(character => character.Spans).ToArray());
        Assert.Equal(0, restored.Cast.Round);
        Assert.All(restored.Cast.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Contains(restored.Cast.Roles, role => role.Kind == CastRoleKind.Character && role.DisplayName == "Tom");

        reopened.RefreshCatalog(CancellationToken.None);
        CastRole narrator = reopened.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);
        reopened.AssignVoice(narrator, Aria, CastingChoices.None);
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            reopened.ReadSnapshot().Cast.StateOf(narrator)?.Assignment);
    }

    [Fact]
    public void A_corrupt_checkpoint_is_silently_not_restored_and_analysis_runs_again()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-checkpoint-corrupt");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = CheckpointEpub(caseDirectory);
        TtsProviderRegistry providers = CastingProviders();
        BookWorkflow workflow = AnalyzedWorkflow(dataRoot, epub, providers);
        string checkpoint = workflow.ReadSnapshot().Import!.Tree.At("analysis", "analysis-checkpoint.json");
        File.WriteAllText(checkpoint, "{ not a checkpoint");

        BookWorkflow reopened = Reopened(
            dataRoot,
            providers,
            (job, cancellation, progress, _) =>
                AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));

        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.Null(reopened.ReadSnapshot().Analysis);
        Assert.Equal(0, reopened.ReadSnapshot().Cast.Round);
        reopened.Import(epub);
        reopened.SetChapterIncluded(
            reopened.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        AnalysisResult rerun = reopened.Analyze();

        Assert.NotEmpty(rerun.Characters);
        Assert.True(File.Exists(reopened.ReadSnapshot().Import!.Tree.At("analysis", "analysis-checkpoint.json")));
    }

    [Fact]
    public void A_restored_row_keeps_its_spans_original_identities_gender_tags_and_overrides()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-checkpoint-gender");
        string dataRoot = Path.Combine(caseDirectory, "data");
        ConversionWorkTree tree = ConversionWorkTree.Open(Path.Combine(dataRoot, "work", "checkpoint-seed"));
        Directory.CreateDirectory(tree.AnalysisDirectory);
        var row = new CharacterReview(
            "3",
            "Tom",
            4,
            ["Tommy"],
            [],
            [new SourceSpan(1, 2, 5), new SourceSpan(2, 0, 1)],
            ["3", "23"],
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                ["3"] = new Dictionary<string, int> { ["he"] = 2 },
                ["23"] = new Dictionary<string, int> { ["she"] = 1 },
            },
            new Dictionary<string, string> { ["3"] = "male", ["23"] = "female" },
            new Dictionary<string, CastingPreference> { ["3"] = CastingPreference.Male });
        AnalysisResult seeded = AnalysisResult.FromRows([row], [new SourceSpan(0, 0, 1)]);
        AnalysisCheckpointStore.Save(tree, seeded);

        BookWorkflow reopened = BookWorkflowFixture.Open(dataRoot);

        AnalysisResult restored = Assert.IsType<AnalysisResult>(reopened.ReadSnapshot().Analysis);
        CharacterReview restoredRow = Assert.Single(restored.Characters);
        Assert.Equal(row.Spans, restoredRow.Spans);
        Assert.Equal(row.OriginalIds, restoredRow.OriginalIds);
        Assert.Equal(row.Aliases, restoredRow.Aliases);
        Assert.Equal(row.PronounsByOriginalId, restoredRow.PronounsByOriginalId);
        Assert.Equal(row.GenderTagByOriginalId, restoredRow.GenderTagByOriginalId);
        Assert.Equal(row.Overrides, restoredRow.Overrides);
        Assert.Equal(seeded.UnknownSpans, restored.UnknownSpans);
        Assert.Equal(CastingPreference.Male, restoredRow.Preference);
    }

    [Fact]
    public void The_checkpoint_does_not_carry_failed_blocks()
    {
        AnalysisResult seeded = AnalysisResult.FromRows(
            [],
            [],
            failedBlocks: [new FailedAnalysisBlock(1, 2)]);
        Assert.Equal(new FailedAnalysisBlock(1, 2), Assert.Single(seeded.FailedBlocks));

        AnalysisResult restored = AnalysisResult.FromJson(seeded.ToJson(), "checkpoint");

        Assert.Empty(restored.FailedBlocks);
        Assert.DoesNotContain("failed_blocks", seeded.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_fresh_import_orphans_the_previous_conversions_checkpoint()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-checkpoint-orphan");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = CheckpointEpub(caseDirectory);
        TtsProviderRegistry providers = CastingProviders();
        BookWorkflow analyzed = AnalyzedWorkflow(dataRoot, epub, providers);
        Assert.NotNull(analyzed.ReadSnapshot().Analysis);

        var importing = BookWorkflowFixture.Open(
            dataRoot,
            () => "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
            providers: providers,
            importerFactory: AnalysisFixtures.StandardImporter());
        ImportResult fresh = importing.Import(epub);
        Directory.SetLastWriteTimeUtc(fresh.Tree.Root, DateTime.UtcNow.AddMinutes(5));

        BookWorkflow reopened = Reopened(dataRoot, providers);

        Assert.Null(reopened.ReadSnapshot().Analysis);
    }
}
