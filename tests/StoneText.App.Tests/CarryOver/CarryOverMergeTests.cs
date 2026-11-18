using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

/// <summary>
/// The merge transfer at the public BookWorkflow seam: a manual merge moves a member's cast
/// assignment and applied carried row to the surviving row when that row holds nothing, ranked by
/// passage count with a manual choice before an automatic one. A survivor that already holds
/// keeps its own choice, the other members' rows leave the layer, a third role stays identical,
/// and no merge reruns matching or rewrites another row's assignment.
/// </summary>
public sealed class CarryOverMergeTests
{
    private const string EdgeId = "edge";
    private const string ConversionId = "12012012-0120-0120-0120-012012012012";

    private static readonly VoiceReference Aria = new(EdgeId, "en-US-AriaNeural");
    private static readonly VoiceReference Carried = new(EdgeId, "en-US-CarriedNeural");
    private static readonly VoiceReference Alternate = new(EdgeId, "en-US-AlternateNeural");

    [Fact]
    public void Merge_moves_the_donor_assignment_and_hint_when_the_survivor_holds_none()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("1", "Tom", passageCount: 2), Character("2", "Anna", passageCount: 5)),
            CastingRegistry(Catalog(Record(Carried.VoiceId))),
            source: Source("first.json", [("10", "Tom"), ("20", "Anna")], Automatic("20", Carried.VoiceId)));
        Assert.False(Row(workflow.ReadSnapshot(), "1").Applied);

        workflow.MergeCharacters("1", "2");

        BookSnapshot merged = workflow.ReadSnapshot();
        CastRole survivorRole = Role(merged, "1");
        Assert.Equal(
            new CastAssignment(Carried, VoiceProvenance.Automatic),
            merged.Cast.StateOf(survivorRole)!.Assignment);
        Assert.Equal(Carried, merged.CarriedCast!.AutomaticHints["1"]);

        CarriedCastRow row = Assert.Single(merged.CarriedCast!.Rows);
        Assert.Equal("1", row.RoleKey);
        Assert.Equal("1", row.CharacterId);
        Assert.Equal("Tom", row.DisplayName);
        Assert.Equal(7, row.PassageCount);
        Assert.Equal("20", row.PreviousCharacterId);
        Assert.Equal("Anna", row.PreviousDisplayName);
        Assert.Equal(1, row.PreviousPassageCount);
        Assert.Equal(CarryOverBand.Exact, row.Band);
        Assert.Equal(Carried, row.Voice);
        Assert.Equal(VoiceProvenance.Automatic, row.Provenance);
        Assert.Null(row.DropReason);
        Assert.False(row.UserDropped);
        Assert.False(merged.CarriedCast!.AutomaticHints.ContainsKey("2"));
    }

    [Fact]
    public void Merge_keeps_the_survivor_choice_and_removes_the_other_members_row()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("1", "Tom", passageCount: 5), Character("2", "Anna", passageCount: 2)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Carried.VoiceId))),
            source: Source(
                "first.json",
                [("10", "Tom"), ("20", "Anna")],
                Automatic("10", Aria.VoiceId),
                Automatic("20", Carried.VoiceId)));

        workflow.MergeCharacters("1", "2");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Automatic),
            merged.Cast.StateOf(Role(merged, "1"))!.Assignment);
        Assert.Equal(Aria, merged.CarriedCast!.AutomaticHints["1"]);
        Assert.False(merged.CarriedCast!.AutomaticHints.ContainsKey("2"));
        Assert.DoesNotContain(Carried, merged.CarriedCast!.AutomaticHints.Values);
        CarriedCastRow row = Assert.Single(merged.CarriedCast!.Rows);
        Assert.Equal("1", row.RoleKey);
        Assert.Equal("10", row.PreviousCharacterId);
    }

    [Fact]
    public void A_member_with_more_passages_beats_a_manual_member_with_fewer()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(
                Character("1", "Tom", passageCount: 1),
                Character("2", "Anna", passageCount: 8),
                Character("3", "Bella", passageCount: 3)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Carried.VoiceId))),
            source: Source(
                "first.json",
                [("20", "Anna"), ("30", "Bella")],
                Automatic("20", Carried.VoiceId),
                Manual("30", Aria.VoiceId)));

        workflow.MergeCharacters("1", "2", "3");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Carried, VoiceProvenance.Automatic),
            merged.Cast.StateOf(Role(merged, "1"))!.Assignment);
        Assert.Equal(Carried, merged.CarriedCast!.AutomaticHints["1"]);
        CarriedCastRow row = Assert.Single(merged.CarriedCast!.Rows);
        Assert.Equal("20", row.PreviousCharacterId);
        Assert.Equal(VoiceProvenance.Automatic, row.Provenance);
        Assert.Equal(12, row.PassageCount);
    }

    [Fact]
    public void Equal_passages_prefer_the_manual_member_over_the_automatic_one()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(
                Character("1", "Tom", passageCount: 1),
                Character("2", "Anna", passageCount: 5),
                Character("3", "Bella", passageCount: 5)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Carried.VoiceId))),
            source: Source(
                "first.json",
                [("20", "Anna"), ("30", "Bella")],
                Automatic("20", Carried.VoiceId),
                Manual("30", Aria.VoiceId)));

        workflow.MergeCharacters("1", "2", "3");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            merged.Cast.StateOf(Role(merged, "1"))!.Assignment);
        Assert.Empty(merged.CarriedCast!.AutomaticHints);
        CarriedCastRow row = Assert.Single(merged.CarriedCast!.Rows);
        Assert.Equal("30", row.PreviousCharacterId);
        Assert.Equal(VoiceProvenance.Manual, row.Provenance);
    }

    [Fact]
    public void Merge_does_not_rerun_matching_and_keeps_the_donor_previous_identity()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("1", "Tom", passageCount: 5), Character("2", "Anna", passageCount: 3)),
            CastingRegistry(Catalog(Record(Carried.VoiceId))),
            source: Source("first.json", [("10", "Tom"), ("20", "Anna")], Automatic("20", Carried.VoiceId)));

        // A fresh match would no longer find the donor's previous name, so a rerun would drop
        // the row instead of transferring it.
        workflow.RenameCharacter("2", "Zara");
        workflow.MergeCharacters("1", "2");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Equal(Carried, merged.CarriedCast!.AutomaticHints["1"]);
        CarriedCastRow row = Assert.Single(merged.CarriedCast!.Rows);
        Assert.Equal("20", row.PreviousCharacterId);
        Assert.Equal("Anna", row.PreviousDisplayName);
        Assert.Equal(CarryOverBand.Exact, row.Band);
    }

    [Fact]
    public void Merge_leaves_a_third_role_assignment_and_carried_row_identical()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(
                Character("1", "Tom", passageCount: 5),
                Character("2", "Anna", passageCount: 2),
                Character("3", "Bella", passageCount: 1)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Carried.VoiceId), Record(Alternate.VoiceId))),
            source: Source(
                "first.json",
                [("10", "Tom"), ("20", "Anna"), ("30", "Bella")],
                Automatic("10", Aria.VoiceId),
                Automatic("20", Carried.VoiceId),
                Automatic("30", Alternate.VoiceId)));
        BookSnapshot before = workflow.ReadSnapshot();
        CastAssignment thirdAssignment = before.Cast.StateOf(Role(before, "3"))!.Assignment!;
        CarriedCastRow thirdRow = Row(before, "3");

        workflow.MergeCharacters("1", "2");

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Equal(thirdAssignment, after.Cast.StateOf(Role(after, "3"))!.Assignment);
        Assert.Equal(thirdRow, Row(after, "3"));
        Assert.Equal(Alternate, after.CarriedCast!.AutomaticHints["3"]);
    }

    [Fact]
    public void Merge_moves_a_manual_assignment_without_a_carried_layer()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("1", "Tom", passageCount: 5), Character("2", "Anna", passageCount: 2)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))));
        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, "2"), Aria, CastingChoices.None);

        workflow.MergeCharacters("1", "2");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Null(merged.CarriedCast);
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            merged.Cast.StateOf(Role(merged, "1"))!.Assignment);
        Assert.DoesNotContain(merged.Cast.Roles, role => role.RoleKey == "2");
    }

    private static BookWorkflow Analyze(
        string analysisJson,
        TtsProviderRegistry providers,
        Action<BookWorkflow>? beforeAnalysis = null,
        CarryOverSource? source = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-merge");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        int conversion = 0;
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => $"{ConversionId}-{++conversion}",
            (_, _, _, _) => AnalysisResult.FromJson(analysisJson, "inline"),
            providers: providers);
        workflow.RefreshCatalog(CancellationToken.None);
        beforeAnalysis?.Invoke(workflow);
        if (source is not null)
            workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);
        workflow.Analyze();
        return workflow;
    }

    private static string AnalysisJson(params string[] rows) =>
        "{\"characters\":[" + string.Join(",", rows) + "]}";

    private static string Character(string id, string name, int passageCount = 1) =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"pronouns":{},"spans":[]}
        """;

    private static CarryOverSource Source(
        string fileName,
        (string Id, string Name)[] characters,
        params CarriedAssignment[] assignments) =>
        new(
            fileName,
            [.. characters.Select(character => new CarriedCharacter(character.Id, character.Name, [], "Unrestricted", 1))],
            assignments);

    private static CarriedAssignment Manual(string role, string voiceId) =>
        new(role, null, EdgeId, voiceId, "manual");

    private static CarriedAssignment Automatic(string role, string voiceId) =>
        new(role, null, EdgeId, voiceId, "automatic");

    private static VoiceCatalogRecord Record(string voiceId) =>
        new(
            new VoiceReference(EdgeId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            VoiceGender.Unknown,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null,
            Multilingual: false);

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) =>
        new(records, "fixture-catalog", DateTimeOffset.UnixEpoch);

    private static TtsProviderRegistry CastingRegistry(TtsCatalogResult catalog) =>
        ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis));

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over merge test never synthesizes.");

    private static CastRole Role(BookSnapshot book, string roleKey) =>
        book.Cast.Roles.Single(role => role.RoleKey == roleKey);

    private static CarriedCastRow Row(BookSnapshot book, string roleKey) =>
        book.CarriedCast!.Rows.Single(row => row.RoleKey == roleKey);
}
