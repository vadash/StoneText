using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

/// <summary>
/// The carry-over a successful analysis applies at the public BookWorkflow seam over canned
/// analyses: a manual choice becomes a manual assignment whatever the ban, accent, catalog,
/// provider, or preference says, a static row's voice wins over it, an automatic choice is
/// re-judged by every rule automatic casting applies and earns a standing hint only when it
/// survives, static roles and their state are never carried, and the whole layer publishes once
/// in the book snapshot until a new analysis rebuilds it.
/// </summary>
public sealed class CarryOverApplyTests
{
    private const string EdgeId = "edge";
    private const string OfflineId = ScriptedProviderDescriptions.WavProviderId;
    private const string ConversionId = "11711711-1717-1717-1717-171717171717";

    private static readonly VoiceReference Aria = new(EdgeId, "en-US-AriaNeural");
    private static readonly VoiceReference Banned = new(EdgeId, "en-US-BannedNeural");
    private static readonly VoiceReference UnknownAccent = new(EdgeId, "de-DE-OtherNeural");
    private static readonly VoiceReference Missing = new(EdgeId, "en-US-MissingNeural");
    private static readonly VoiceReference StaticVoice = new(EdgeId, "en-US-StaticNeural");
    private static readonly VoiceReference Female = new(EdgeId, "en-US-FemaleNeural");
    private static readonly VoiceReference Carried = new(EdgeId, "en-US-CarriedNeural");
    private static readonly VoiceReference Alternate = new(EdgeId, "en-US-AlternateNeural");
    private static readonly VoiceReference NarratorVoice = new(EdgeId, "en-US-NarratorNeural");
    private static readonly VoiceReference UnknownVoice = new(EdgeId, "en-US-UnknownNeural");
    private static readonly VoiceReference Remembered = new(OfflineId, ScriptedProviderDescriptions.FemaleFallbackVoice);

    [Fact]
    public void Carried_manual_voice_applies_while_its_provider_is_unavailable_and_readiness_names_the_reason()
    {
        var unavailable = ScriptedProviderDescriptions.Edge with
        {
            Available = false,
            AvailabilityReason = "Edge synthesis is not installed.",
        };
        var providers = new TtsProviderRegistry(
            new ScriptedProvider(Catalog(), NoSynthesis, unavailable),
            ScriptedProviderDescriptions.OfflineCastingProvider());

        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            providers,
            source: Source("first.json", [("1", "Tom")], Manual("1", Aria.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        CastRole role = book.Cast.Roles.Single(candidate => candidate.RoleKey == "2");
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), book.Cast.StateOf(role)!.Assignment);
        CastRoleProblem problem = book.Cast.Readiness.Problems.Single(candidate => candidate.Role.RoleKey == "2");
        Assert.Equal("Edge synthesis is not installed.", problem.Reason);
    }

    [Fact]
    public void Carried_manual_voice_applies_while_the_catalog_does_not_list_it_and_readiness_names_the_voice()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            CastingRegistry(Catalog(Record("en-US-OtherNeural"))),
            source: Source("first.json", [("1", "Tom")], Manual("1", Aria.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        CastRole role = book.Cast.Roles.Single(candidate => candidate.RoleKey == "2");
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), book.Cast.StateOf(role)!.Assignment);
        CastRoleProblem problem = book.Cast.Readiness.Problems.Single(candidate => candidate.Role.RoleKey == "2");
        Assert.Contains(Aria.VoiceId, problem.Reason);
        Assert.Contains("catalog", problem.Reason);
    }

    [Fact]
    public void Carried_manual_voice_survives_a_ban_an_accent_exclusion_and_a_disagreeing_gender_preference()
    {
        var banned = new HashSet<VoiceReference> { Banned };
        BookWorkflow workflow = Analyze(
            AnalysisJson(
                Character("2", "Tom"),
                Character("3", "Anna"),
                Character("4", "Leo", pronouns: """{"he":2}""")),
            CastingRegistry(Catalog(
                Record(Banned.VoiceId),
                Record(UnknownAccent.VoiceId, accent: VoiceAccent.Unknown),
                Record(Female.VoiceId, VoiceGender.Female))),
            excludedVoices: () => banned,
            source: Source(
                "first.json",
                [("11", "Tom"), ("12", "Anna"), ("13", "Leo")],
                Manual("11", Banned.VoiceId),
                Manual("12", UnknownAccent.VoiceId),
                Manual("13", Female.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        string[] roleKeys = ["2", "3", "4"];
        CastAssignment?[] expected =
        [
            new CastAssignment(Banned, VoiceProvenance.Manual),
            new CastAssignment(UnknownAccent, VoiceProvenance.Manual),
            new CastAssignment(Female, VoiceProvenance.Manual),
        ];
        Assert.Equal(
            expected,
            roleKeys
                .Select(key => book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == key))!.Assignment)
                .ToArray());
    }

    [Fact]
    public void Carried_automatic_voice_applies_as_an_automatic_assignment_and_exposes_its_hint()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            CastingRegistry(Catalog(Record(Carried.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Automatic("1", Carried.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        CarriedCastLayer layer = book.CarriedCast!;
        CarriedCastRow row = Assert.Single(layer.Rows);
        CastRole role = book.Cast.Roles.Single(candidate => candidate.RoleKey == "2");
        Assert.True(row.Applied);
        Assert.Null(row.DropReason);
        Assert.Equal(new CastAssignment(Carried, VoiceProvenance.Automatic), row.Assignment);
        Assert.Equal(new CastAssignment(Carried, VoiceProvenance.Automatic), book.Cast.StateOf(role)!.Assignment);
        Assert.Equal(Carried, Assert.Single(layer.AutomaticHints).Value);
        Assert.Equal("2", Assert.Single(layer.AutomaticHints).Key);
    }

    [Fact]
    public void Carried_automatic_voice_is_skipped_for_every_automatic_conflict_with_its_own_reason()
    {
        var banned = new HashSet<VoiceReference> { Banned };
        var offline = new ScriptedProvider(
            Catalog(),
            NoSynthesis,
            ScriptedProviderDescriptions.Local("offline-model") with
            {
                Available = false,
                AvailabilityReason = "The offline model is not installed.",
            });
        var providers = new TtsProviderRegistry(
            new ScriptedProvider(Catalog(
                Record("en-US-MultiNeural", multilingual: true),
                Record(Banned.VoiceId),
                Record(UnknownAccent.VoiceId, accent: VoiceAccent.Unknown),
                Record(StaticVoice.VoiceId),
                Record(Female.VoiceId, VoiceGender.Female)),
                NoSynthesis),
            offline);

        BookWorkflow workflow = Analyze(
            AnalysisJson(
                Character("2", "Alpha"),
                Character("3", "Bravo"),
                Character("4", "Charlie"),
                Character("5", "Delta"),
                Character("6", "Echo"),
                Character("7", "Foxtrot"),
                Character("8", "Golf", pronouns: """{"he":1}""")),
            providers,
            excludedVoices: () => banned,
            beforeAnalysis: book => book.AssignVoice(FixedRole(book, CastRoleKind.Narrator), StaticVoice, CastingChoices.None),
            source: Source(
                "first.json",
                [("102", "Alpha"), ("103", "Bravo"), ("104", "Charlie"), ("105", "Delta"),
                 ("106", "Echo"), ("107", "Foxtrot"), ("108", "Golf")],
                Automatic("102", "en-US-MultiNeural"),
                Automatic("103", Banned.VoiceId),
                Automatic("104", UnknownAccent.VoiceId),
                Automatic("105", Missing.VoiceId),
                Automatic("106", "en-US-OfflineNeural", "offline-model"),
                Automatic("107", StaticVoice.VoiceId),
                Automatic("108", Female.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        CarriedCastLayer layer = book.CarriedCast!;
        Assert.Equal(7, layer.Rows.Count);
        Assert.Empty(layer.AutomaticHints);
        Assert.All(layer.Rows, row => Assert.False(row.Applied));
        Assert.Contains("multilingual", Row(layer, "2").DropReason!);
        Assert.Contains("banned", Row(layer, "3").DropReason!);
        Assert.Contains("accent", Row(layer, "4").DropReason!);
        Assert.Contains("catalog", Row(layer, "5").DropReason!);
        Assert.Contains("The offline model is not installed.", Row(layer, "6").DropReason!);
        Assert.Contains("Narrator", Row(layer, "7").DropReason!);
        Assert.Contains("Male", Row(layer, "8").DropReason!);
        string[] conflictKeys = ["2", "3", "4", "5", "6", "7", "8"];
        Assert.All(
            conflictKeys,
            key => Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == key))!.Assignment));
    }

    [Fact]
    public void Static_roles_are_never_carried_and_remembered_static_voices_still_win()
    {
        TtsCatalogResult? catalogBeforeAnalysis = null;
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom", passageCount: 2)),
            CastingRegistry(Catalog(
                Record(NarratorVoice.VoiceId),
                Record("en-US-SourceFemaleNeural"),
                Record("en-US-SourceMaleNeural"),
                Record(UnknownVoice.VoiceId),
                Record(Aria.VoiceId))),
            rememberedVoices: () => [new RememberedVoice("narrator", Remembered.Provider, Remembered.VoiceId)],
            beforeAnalysis: book => catalogBeforeAnalysis = book.ReadSnapshot().Cast.Catalog,
            source: Source(
                "first.json",
                [("1", "Tom")],
                Manual("narrator", NarratorVoice.VoiceId),
                Manual("fallback-female", "en-US-SourceFemaleNeural"),
                Manual("fallback-male", "en-US-SourceMaleNeural"),
                Manual("unknown-speaker", UnknownVoice.VoiceId),
                Manual("1", Aria.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Remembered, VoiceProvenance.Manual), AssignmentOf(book, CastRoleKind.Narrator));
        Assert.Null(AssignmentOf(book, CastRoleKind.FallbackFemale));
        Assert.Null(AssignmentOf(book, CastRoleKind.FallbackMale));
        Assert.Null(AssignmentOf(book, CastRoleKind.UnknownSpeaker));
        CarriedCastRow row = Assert.Single(book.CarriedCast!.Rows);
        Assert.Equal("2", row.RoleKey);
        Assert.True(row.Applied);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), row.Assignment);
        Assert.Equal(new AccentSelection(Us: true, Uk: true, Other: false), book.Cast.Accents);
        Assert.Same(catalogBeforeAnalysis, book.Cast.Catalog);
    }

    [Fact]
    public void A_previous_row_without_a_voice_yields_a_layer_row_without_a_voice_and_without_a_drop_reason()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            source: Source("first.json", [("1", "Tom")]));

        BookSnapshot book = workflow.ReadSnapshot();
        CarriedCastRow row = Assert.Single(book.CarriedCast!.Rows);
        Assert.Null(row.Voice);
        Assert.Null(row.Provenance);
        Assert.Null(row.DropReason);
        Assert.False(row.Applied);
        Assert.Null(row.Assignment);
        Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
    }

    [Fact]
    public void One_snapshot_publishes_the_source_file_and_the_row_facts()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            source: Source(
                "exported-cast.json",
                [("1", "Tom"), ("9", "Tom")],
                Manual("1", Aria.VoiceId)));

        BookSnapshot book = workflow.ReadSnapshot();
        CarriedCastLayer layer = book.CarriedCast!;
        Assert.Equal("exported-cast.json", layer.SourceFileName);
        CarriedCastRow row = Assert.Single(layer.Rows);
        Assert.Equal("2", row.CharacterId);
        Assert.Equal("Tom", row.DisplayName);
        Assert.Equal(1, row.PassageCount);
        Assert.Equal("1", row.PreviousCharacterId);
        Assert.Equal("Tom", row.PreviousDisplayName);
        Assert.Equal(CarryOverBand.Exact, row.Band);
        Assert.True(row.Ambiguous);
    }

    [Fact]
    public void A_fresh_import_clears_the_layer_and_source_and_a_new_analysis_rebuilds_the_layer()
    {
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            source: Source("first.json", [("1", "Tom")], Manual("1", Aria.VoiceId)));
        Assert.NotNull(workflow.ReadSnapshot().CarriedCast);

        string otherDirectory = WorkPaths.NewCaseDirectory("carryover-fresh");
        string otherEpub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(otherDirectory, "other.epub");
        workflow.Import(otherEpub);
        BookSnapshot cleared = workflow.ReadSnapshot();
        Assert.Null(cleared.CarriedCast);
        Assert.Null(cleared.CarryOver);

        workflow.AttachCarryOver(
            cleared.Import!.ConversionId,
            Source("second.json", [("1", "Tom")], Manual("1", Aria.VoiceId)));
        workflow.Analyze();

        Assert.Equal("second.json", workflow.ReadSnapshot().CarriedCast!.SourceFileName);
    }

    [Fact]
    public void Randomize_still_treats_a_carried_automatic_row_as_an_ordinary_automatic_row()
    {
        var banned = new HashSet<VoiceReference>();
        BookWorkflow workflow = Analyze(
            AnalysisJson(Character("2", "Tom")),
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

        CarriedCastLayer layer = workflow.ReadSnapshot().CarriedCast!;
        Assert.Equal(Carried, layer.AutomaticHints["2"]);

        banned.Add(Carried);
        workflow.Randomize(new CastingChoices(new AccentSelection(Us: true, Uk: true, Other: false)) { Banned = banned });

        BookSnapshot book = workflow.ReadSnapshot();
        CastAssignment recast = book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment!;
        Assert.Equal(VoiceProvenance.Automatic, recast.Provenance);
        Assert.NotEqual(Carried, recast.Voice);
        Assert.Same(layer, book.CarriedCast);
        Assert.Equal(Carried, book.CarriedCast!.AutomaticHints["2"]);
    }

    private static BookWorkflow Analyze(
        string analysisJson,
        TtsProviderRegistry providers,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Func<IReadOnlyList<RememberedVoice>>? rememberedVoices = null,
        Action<BookWorkflow>? beforeAnalysis = null,
        CarryOverSource? source = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-apply");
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
            excludedVoices: excludedVoices,
            rememberedVoices: rememberedVoices);
        workflow.RefreshCatalog(CancellationToken.None);
        beforeAnalysis?.Invoke(workflow);
        if (source is not null)
            workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);
        workflow.Analyze();
        return workflow;
    }

    private static string AnalysisJson(params string[] rows) =>
        "{\"characters\":[" + string.Join(",", rows) + "]}";

    private static string Character(
        string id, string name, int passageCount = 1, string pronouns = "{}") =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"pronouns":{{pronouns}},"spans":[]}
        """;

    private static CarryOverSource Source(
        string fileName,
        (string Id, string Name)[] characters,
        params CarriedAssignment[] assignments) =>
        new(
            fileName,
            [.. characters.Select(character => new CarriedCharacter(character.Id, character.Name, [], "Unrestricted", 1))],
            assignments);

    private static CarriedAssignment Manual(string role, string voiceId, string provider = EdgeId) =>
        new(role, null, provider, voiceId, "manual");

    private static CarriedAssignment Automatic(string role, string voiceId, string provider = EdgeId) =>
        new(role, null, provider, voiceId, "automatic");

    private static VoiceCatalogRecord Record(
        string voiceId,
        VoiceGender gender = VoiceGender.Unknown,
        VoiceAccent accent = VoiceAccent.Us,
        bool multilingual = false) =>
        new(
            new VoiceReference(EdgeId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            gender,
            accent,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null,
            Multilingual: multilingual);

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) =>
        new(records, "fixture-catalog", DateTimeOffset.UnixEpoch);

    private static TtsProviderRegistry CastingRegistry(TtsCatalogResult catalog) =>
        ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis));

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A casting test never synthesizes.");

    private static CastRole FixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    private static CastAssignment? AssignmentOf(BookSnapshot book, CastRoleKind kind) =>
        book.Cast.StateOf(book.Cast.Roles.Single(role => role.Kind == kind))!.Assignment;

    private static CarriedCastRow Row(CarriedCastLayer layer, string roleKey) =>
        layer.Rows.Single(row => row.RoleKey == roleKey);
}
