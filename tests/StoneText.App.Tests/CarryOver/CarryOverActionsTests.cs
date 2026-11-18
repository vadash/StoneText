using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

/// <summary>
/// Dropping, restoring, and replacing a carried row at the public BookWorkflow seam: a drop takes
/// the carried assignment out of the cast and its hint out of the layer, a restore writes the same
/// assignment back, a pass that already moved the row keeps its voice, a conflict-dropped row
/// offers neither action, and a manual choice either removes the row or adopts it as the user's
/// own.
/// </summary>
public sealed class CarryOverActionsTests
{
    private const string EdgeId = "edge";
    private const string OfflineId = ScriptedProviderDescriptions.WavProviderId;
    private const string ConversionId = "11811811-1818-1818-1818-181818181818";

    private static readonly VoiceReference Aria = new(EdgeId, "en-US-AriaNeural");
    private static readonly VoiceReference Banned = new(EdgeId, "en-US-BannedNeural");
    private static readonly VoiceReference Carried = new(EdgeId, "en-US-CarriedNeural");
    private static readonly VoiceReference Alternate = new(EdgeId, "en-US-AlternateNeural");
    private static readonly VoiceReference NarratorVoice = new(EdgeId, "en-US-NarratorNeural");
    private static readonly VoiceReference UnknownVoice = new(EdgeId, "en-US-UnknownNeural");

    [Fact]
    public void Drop_removes_a_kept_automatic_assignment_and_restore_returns_it()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(Record(Carried.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Automatic("1", Carried.VoiceId)));
        Assert.Equal(Carried, workflow.ReadSnapshot().CarriedCast!.AutomaticHints["2"]);

        Assert.True(workflow.DropCarriedVoice("2"));

        BookSnapshot dropped = workflow.ReadSnapshot();
        Assert.Null(dropped.Cast.StateOf(Role(dropped, "2"))!.Assignment);
        Assert.Empty(dropped.CarriedCast!.AutomaticHints);
        Assert.True(Row(dropped, "2").UserDropped);
        Assert.False(workflow.DropCarriedVoice("2"));

        Assert.True(workflow.RestoreCarriedVoice("2"));

        BookSnapshot restored = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Carried, VoiceProvenance.Automatic),
            restored.Cast.StateOf(Role(restored, "2"))!.Assignment);
        Assert.Equal(Carried, restored.CarriedCast!.AutomaticHints["2"]);
        Assert.False(Row(restored, "2").UserDropped);
        Assert.False(workflow.RestoreCarriedVoice("2"));
    }

    [Fact]
    public void Drop_removes_a_carried_manual_assignment_and_restore_returns_it()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Manual("1", Aria.VoiceId)));

        workflow.DropCarriedVoice("2");

        BookSnapshot dropped = workflow.ReadSnapshot();
        Assert.Null(dropped.Cast.StateOf(Role(dropped, "2"))!.Assignment);
        Assert.True(Row(dropped, "2").UserDropped);

        workflow.RestoreCarriedVoice("2");

        BookSnapshot restored = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            restored.Cast.StateOf(Role(restored, "2"))!.Assignment);
        Assert.False(Row(restored, "2").UserDropped);
    }

    [Fact]
    public void Drop_after_a_pass_moved_the_row_keeps_the_pass_voice_and_only_removes_the_hint()
    {
        var banned = new HashSet<VoiceReference>();
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(
                Record(Carried.VoiceId),
                Record(Alternate.VoiceId),
                Record(NarratorVoice.VoiceId),
                Record(UnknownVoice.VoiceId))),
            excludedVoices: () => banned,
            beforeAnalysis: book =>
            {
                book.AssignVoice(FixedRole(book, CastRoleKind.Narrator), NarratorVoice, CastingChoices.None);
                book.AssignVoice(FixedRole(book, CastRoleKind.UnknownSpeaker), UnknownVoice, CastingChoices.None);
                book.AssignVoice(FixedRole(book, CastRoleKind.FallbackFemale), new VoiceReference(OfflineId, ScriptedProviderDescriptions.FemaleFallbackVoice), CastingChoices.None);
                book.AssignVoice(FixedRole(book, CastRoleKind.FallbackMale), new VoiceReference(OfflineId, ScriptedProviderDescriptions.MaleFallbackVoice), CastingChoices.None);
            },
            source: Source("first.json", [("1", "Tom")], Automatic("1", Carried.VoiceId)));
        Assert.Equal(Carried, workflow.ReadSnapshot().CarriedCast!.AutomaticHints["2"]);

        banned.Add(Carried);
        workflow.Randomize(new CastingChoices(new AccentSelection(Us: true, Uk: true, Other: false)) { Banned = banned });
        BookSnapshot moved = workflow.ReadSnapshot();
        CastAssignment recast = moved.Cast.StateOf(Role(moved, "2"))!.Assignment!;
        Assert.NotEqual(Carried, recast.Voice);

        workflow.DropCarriedVoice("2");

        BookSnapshot dropped = workflow.ReadSnapshot();
        Assert.Equal(recast, dropped.Cast.StateOf(Role(dropped, "2"))!.Assignment);
        Assert.False(dropped.CarriedCast!.AutomaticHints.ContainsKey("2"));
        Assert.Equal(Carried, Row(dropped, "2").Voice);
        Assert.True(Row(dropped, "2").UserDropped);
    }

    [Fact]
    public void A_conflict_dropped_row_offers_no_drop_and_no_restore()
    {
        var banned = new HashSet<VoiceReference> { Banned };
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(Record(Banned.VoiceId))),
            excludedVoices: () => banned,
            source: Source("first.json", [("1", "Tom")], Automatic("1", Banned.VoiceId)));
        CarriedCastRow before = Row(workflow.ReadSnapshot(), "2");
        Assert.NotNull(before.DropReason);

        workflow.DropCarriedVoice("2");
        workflow.RestoreCarriedVoice("2");

        BookSnapshot after = workflow.ReadSnapshot();
        CarriedCastRow row = Row(after, "2");
        Assert.Equal(before.DropReason, row.DropReason);
        Assert.False(row.UserDropped);
        Assert.Null(after.Cast.StateOf(Role(after, "2"))!.Assignment);
    }

    [Fact]
    public void A_manual_choice_of_another_voice_removes_the_carried_row_and_its_hint()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(Record(Carried.VoiceId), Record(Alternate.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Automatic("1", Carried.VoiceId)));
        Assert.Single(workflow.ReadSnapshot().CarriedCast!.Rows);

        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, "2"), Alternate, CastingChoices.None);

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Empty(after.CarriedCast!.Rows);
        Assert.Empty(after.CarriedCast!.AutomaticHints);
        Assert.Equal(
            new CastAssignment(Alternate, VoiceProvenance.Manual),
            after.Cast.StateOf(Role(after, "2"))!.Assignment);
    }

    [Fact]
    public void A_manual_choice_of_the_carried_voice_keeps_the_row_and_clears_a_user_drop()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 5)),
            CastingRegistry(Catalog(Record(Carried.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Automatic("1", Carried.VoiceId)));
        workflow.DropCarriedVoice("2");
        Assert.True(Row(workflow.ReadSnapshot(), "2").UserDropped);

        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, "2"), Carried, CastingChoices.None);

        BookSnapshot after = workflow.ReadSnapshot();
        CarriedCastRow row = Assert.Single(after.CarriedCast!.Rows);
        Assert.False(row.UserDropped);
        Assert.True(row.Applied);
        Assert.Equal(
            new CastAssignment(Carried, VoiceProvenance.Manual),
            after.Cast.StateOf(Role(after, "2"))!.Assignment);

        // The adopted row is a "yours" row: Drop removes the manual assignment because the cast
        // still holds the carried voice, and Restore writes the carried assignment back.
        Assert.True(workflow.DropCarriedVoice("2"));
        BookSnapshot dropped = workflow.ReadSnapshot();
        Assert.Null(dropped.Cast.StateOf(Role(dropped, "2"))!.Assignment);
        Assert.True(Row(dropped, "2").UserDropped);

        workflow.RestoreCarriedVoice("2");
        BookSnapshot restored = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(Carried, VoiceProvenance.Automatic),
            restored.Cast.StateOf(Role(restored, "2"))!.Assignment);
        Assert.Equal(Carried, restored.CarriedCast!.AutomaticHints["2"]);
    }

    private static BookWorkflow Analyze(
        string analysisJson,
        TtsProviderRegistry providers,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Action<BookWorkflow>? beforeAnalysis = null,
        CarryOverSource? source = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-actions");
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
            providers: providers,
            excludedVoices: excludedVoices);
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
        throw new NotSupportedException("A carry-over action test never synthesizes.");

    private static CastRole Role(BookSnapshot book, string roleKey) =>
        book.Cast.Roles.Single(role => role.RoleKey == roleKey);

    private static CastRole FixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    private static CarriedCastRow Row(BookSnapshot book, string roleKey) =>
        book.CarriedCast!.Rows.Single(row => row.RoleKey == roleKey);
}
