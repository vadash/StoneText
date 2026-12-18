using System.Text.Json.Nodes;
using Serilog.Events;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverPersistenceTests
{
    private static readonly VoiceReference Voice = new("edge", "en-US-VoiceNeural");
    private static readonly VoiceReference SecondVoice = new("edge", "en-US-VoiceOtherNeural");

    [Fact]
    public void Atomic_round_trip_preserves_decisions_and_writes_only_the_minimal_document()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-store-roundtrip");
        ConversionWorkTree tree = ConversionWorkTree.Open(Path.Combine(caseDirectory, "data", "work", "conversion"));
        Directory.CreateDirectory(tree.Root);
        var review = new CarryOverReview(
            "books/previous.json",
            [
                new CarryOverCandidate(
                    "2",
                    "old-2",
                    "Tom",
                    "Tom",
                    100,
                    100,
                    100,
                    1,
                    1,
                    CarryOverBand.Exact,
                    Ambiguous: false,
                    Contaminated: false,
                    Eligible: true,
                    Voice: Voice,
                    Provenance: VoiceProvenance.Manual,
                    ConflictReason: null,
                    Selected: true,
                    Applied: true,
                    Aliases: ["raw destination alias"],
                    Samples: ["raw destination sample"],
                    SemanticPromoted: true,
                    SemanticEvidence: "Short semantic evidence.",
                    PreviousAssignment: new CastAssignment(new VoiceReference("edge", "prior"), VoiceProvenance.Automatic)),
            ],
            MinorHiddenCount: 1)
        {
            Pending = false,
        };

        CarryOverReviewStore.Save(tree, review);
        CarryOverReviewStore.Save(tree, review with { MinorHiddenCount = 2 });
        CarryOverReview? loaded = CarryOverReviewStore.Load(tree);

        Assert.NotNull(loaded);
        Assert.Equal(review.SourcePath, loaded.SourcePath);
        Assert.Equal(2, loaded.MinorHiddenCount);
        Assert.False(loaded.Pending);
        CarryOverCandidate candidate = Assert.Single(loaded.Candidates);
        Assert.True(candidate.Selected);
        Assert.True(candidate.Applied);
        Assert.Equal(Voice, candidate.Voice);
        Assert.Equal("prior", candidate.PreviousAssignment!.Voice.VoiceId);
        Assert.True(candidate.SemanticPromoted);
        Assert.Equal("Short semantic evidence.", candidate.SemanticEvidence);
        Assert.Empty(Directory.GetFiles(tree.Root, "*.tmp", SearchOption.AllDirectories));

        JsonNode root = JsonNode.Parse(File.ReadAllText(tree.At("carry-over.json")))!;
        JsonObject document = root.AsObject();
        Assert.Equal(
            ["candidates", "minor_hidden_count", "pending", "source_path"],
            document.Select(property => property.Key).OrderBy(key => key, StringComparer.Ordinal));
        string json = document.ToJsonString();
        Assert.DoesNotContain("sha256", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fingerprint", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("prompt", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("model", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("timestamp", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("aliases", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("samples", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("raw destination", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Analysis_writes_the_initial_unselected_review_beside_the_conversion()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-analysis", analyze: true);

        Assert.True(File.Exists(imported.Tree.At("carry-over.json")));
        CarryOverReview? stored = CarryOverReviewStore.Load(imported.Tree);
        Assert.NotNull(stored);
        Assert.Single(stored.Candidates);
        Assert.False(stored.Candidates[0].Selected);
        Assert.False(stored.Candidates[0].Applied);
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        CarryOverReview? applied = CarryOverReviewStore.Load(imported.Tree);
        Assert.NotNull(applied);
        Assert.True(applied.Candidates[0].Selected);
        Assert.True(applied.Candidates[0].Applied);
    }

    [Fact]
    public void Analysis_keeps_its_review_and_warns_when_the_review_cannot_be_saved()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-analysis-unwritable", analyze: false);
        Directory.CreateDirectory(imported.Tree.At("carry-over.json"));
        using var logs = new LogCapture();

        AnalysisResult analysis = workflow.Analyze();

        Assert.Single(analysis.Characters);
        Assert.Single(workflow.ReadSnapshot().CarryOverReview!.Candidates);
        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("carry-over", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplySelectedCarryOver_keeps_its_effect_and_warns_when_the_review_cannot_be_saved()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-apply-unwritable", analyze: true);
        workflow.SelectCertainCarryOver();
        MakeReviewUnwritable(imported);
        using var logs = new LogCapture();

        bool applied = workflow.ApplySelectedCarryOver();

        Assert.True(applied);
        BookSnapshot book = workflow.ReadSnapshot();
        CastRole role = book.Cast.Roles.Single(item => item.RoleKey == "2");
        Assert.Equal(Voice, book.Cast.StateOf(role)!.Assignment!.Voice);
        Assert.True(book.CarryOverReview!.Candidates.Single().Applied);
        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("carry-over", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AttachCarryOver_clears_its_review_and_warns_when_the_stored_review_cannot_be_deleted()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-delete-unremovable", analyze: true);
        CarryOverSource source = workflow.ReadSnapshot().CarryOver!;
        MakeReviewUnwritable(imported);
        using var logs = new LogCapture();

        workflow.AttachCarryOver(imported.ConversionId, source);

        Assert.Null(workflow.ReadSnapshot().CarryOverReview);
        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("carry-over", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RenameCharacter_keeps_its_effect_and_warns_when_the_review_cannot_be_saved()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-rename-unwritable", analyze: true);
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        MakeReviewUnwritable(imported);
        using var logs = new LogCapture();

        AnalysisResult renamed = workflow.RenameCharacter("2", "Tommy");

        Assert.Equal("Tommy", renamed.Characters.Single(character => character.CharacterId == "2").DisplayName);
        Assert.True(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single().Stale);
        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("carry-over", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AssignVoice_keeps_its_effect_and_warns_when_the_review_cannot_be_saved()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-assign-unwritable", analyze: true);
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        MakeReviewUnwritable(imported);
        using var logs = new LogCapture();
        BookSnapshot before = workflow.ReadSnapshot();
        CastRole role = before.Cast.Roles.Single(item => item.RoleKey == "2");

        workflow.AssignVoice(role, SecondVoice, CastingChoices.None);

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(SecondVoice, VoiceProvenance.Manual), after.Cast.StateOf(role)!.Assignment);
        Assert.True(after.CarryOverReview!.Candidates.Single().Replaced);
        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("carry-over", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rename_and_manual_voice_edits_persist_the_reconciled_review_to_disk()
    {
        (BookWorkflow workflow, ImportResult imported) = WorkflowWithSource("carryover-store-review-edits", analyze: true);
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());

        workflow.RenameCharacter("2", "Tommy");
        CarryOverReview? stale = CarryOverReviewStore.Load(imported.Tree);
        Assert.NotNull(stale);
        Assert.True(stale.Candidates.Single().Stale);

        BookSnapshot before = workflow.ReadSnapshot();
        CastRole role = before.Cast.Roles.Single(item => item.RoleKey == "2");
        workflow.AssignVoice(role, SecondVoice, CastingChoices.None);
        CarryOverReview? replaced = CarryOverReviewStore.Load(imported.Tree);
        Assert.NotNull(replaced);
        Assert.True(replaced.Candidates.Single().Replaced);
    }

    [Fact]
    public void Normal_restart_without_a_recoverable_conversion_does_not_restore_the_review()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-store-normal-restart");
        string dataRoot = Path.Combine(caseDirectory, "data");
        ConversionWorkTree tree = ConversionWorkTree.Open(Path.Combine(dataRoot, "work", "old-conversion"));
        Directory.CreateDirectory(tree.Root);
        CarryOverReviewStore.Save(tree, new CarryOverReview("old.json", [], 0));

        BookWorkflow reopened = BookWorkflowFixture.Open(dataRoot);

        Assert.Null(reopened.ReadSnapshot().CarryOverReview);
        Assert.Null(reopened.ReadSnapshot().CarryOver);
    }

    [Fact]
    public async Task Recovery_restores_the_same_conversion_review_and_carried_rows()
    {
        string? restoredSource = null;
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-store-recovery");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        CastRoleState tom = ready.Workflow.ReadSnapshot().Cast.RoleStates.Single(state => state.Role.CharacterId == "1");
        CastAssignment assignment = tom.Assignment!;
        var review = new CarryOverReview(
            "books/previous.json",
            [
                new CarryOverCandidate(
                    "1",
                    "old-1",
                    tom.Role.DisplayName,
                    "Tom",
                    tom.Role.PassageCount,
                    100,
                    100,
                    1,
                    1,
                    CarryOverBand.Exact,
                    Ambiguous: false,
                    Contaminated: false,
                    Eligible: true,
                    Voice: assignment.Voice,
                    Provenance: assignment.Provenance,
                    ConflictReason: null,
                    Selected: true,
                    Applied: true),
            ],
            MinorHiddenCount: 0)
        {
            Pending = false,
        };
        CarryOverReviewStore.Save(ready.Tree, review);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        CarryOverReview? restored = null;
        CarriedCastLayer? restoredLayer = null;
        var progress = new InlineProgress(report =>
        {
            if (report.Stage != "synthesizing" || restored is not null)
                return;
            restored = reopened.ReadSnapshot().CarryOverReview;
            restoredLayer = reopened.ReadSnapshot().CarriedCast;
            restoredSource = reopened.ReadSnapshot().CarryOver?.FileName;
        });

        await reopened.ResumeConversionAsync(CancellationToken.None, progress).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotNull(restored);
        Assert.Equal(review.SourcePath, restored.SourcePath);
        Assert.True(restored.Candidates.Single().Applied);
        Assert.NotNull(restoredLayer);
        Assert.Equal(assignment.Voice, restoredLayer.Rows.Single().Voice);
        Assert.Equal("previous.json", restoredSource);
    }

    private static (BookWorkflow Workflow, ImportResult Imported) WorkflowWithSource(string label, bool analyze)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(label);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        AnalysisResult analysis = AnalysisResult.FromJson(
            """{"characters":[{"character_id":"2","display_name":"Tom","passage_count":100,"spans":[]}]}""",
            "inline");
        TtsCatalogResult catalog = new(
            [
                new VoiceCatalogRecord(
                    Voice,
                    BuiltIn: true,
                    "Voice",
                    Description: null,
                    VoiceGender.Male,
                    VoiceAccent.Us,
                    SourceRevision: "revision",
                    Available: true,
                    ProblemReason: null),
                new VoiceCatalogRecord(
                    SecondVoice,
                    BuiltIn: true,
                    "Second Voice",
                    Description: null,
                    VoiceGender.Male,
                    VoiceAccent.Us,
                    SourceRevision: "revision",
                    Available: true,
                    ProblemReason: null),
            ],
            "revision",
            DateTimeOffset.UnixEpoch);
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            analyzeRun: (_, _, _, _) => analysis,
            providers: ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis)));
        ImportResult imported = workflow.ReadSnapshot().Import!;
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AttachCarryOver(
            imported.ConversionId,
            new CarryOverSource(
                "previous.json",
                [new CarriedCharacter("1", "Tom", [], "", 100)],
                [new CarriedAssignment("1", "1", Voice.Provider, Voice.VoiceId, "manual")],
                "books/previous.json"));
        if (analyze)
            workflow.Analyze();
        return (workflow, imported);
    }

    private static void MakeReviewUnwritable(ImportResult imported)
    {
        string path = imported.Tree.At("carry-over.json");
        File.Delete(path);
        Directory.CreateDirectory(path);
    }

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over persistence test never synthesizes.");
}
