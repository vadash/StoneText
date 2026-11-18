using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Carried hints through the public workflow seam over canned analyses: a hint a real carry-over
/// publishes is forced for its character but never at the cost of a character whose pool is only
/// that voice, it survives later rounds, a manual assignment never moves, a static role's voice is
/// never placed on a character, the same inputs reproduce the same offer and cast, and a fresh
/// analysis clears the layer so the next round plans the ordinary way. The voice ids are chosen
/// so round 1's ordinary ranking for the carried role prefers Ana over the hinted Christopher,
/// which lets the hint assertions disagree with a leaked hint.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    private const string CarriedEdgeId = "edge";
    private const string CarriedOfflineId = ScriptedProviderDescriptions.WavProviderId;
    private const string CarriedConversionId = "18118118-1818-1818-1818-181818181818";

    private static readonly VoiceReference HintVoice = new(CarriedEdgeId, "en-US-ChristopherNeural");
    private static readonly VoiceReference FirstFemale = new(CarriedEdgeId, "en-US-AnaNeural");
    private static readonly VoiceReference SecondFemale = new(CarriedEdgeId, "en-US-AriaNeural");
    private static readonly VoiceReference NarratorVoice = new(CarriedEdgeId, "en-US-EricNeural");
    private static readonly VoiceReference UnknownVoice = new(CarriedEdgeId, "en-US-RogerNeural");

    [Fact]
    public void A_higher_count_newcomer_takes_the_carried_hint_and_the_carried_character_takes_a_distinct_voice()
    {
        BookWorkflow workflow = CarriedWorkflow(
            CarriedAnalysis(
                CarriedCharacterRow("2", "Tom"),
                CarriedCharacterRow("3", "New", passageCount: 5, pronouns: """{"he":2}""")),
            CarriedSource(CarriedAutomatic("1", HintVoice)));

        Assert.Equal(HintVoice, CarriedAssignmentOf(workflow, "2")!.Voice);
        Assert.Equal(HintVoice, workflow.ReadSnapshot().CarriedCast!.AutomaticHints["2"]);

        workflow.Randomize(new CastingChoices(AllAccents));

        BookSnapshot book = workflow.ReadSnapshot();
        CastAssignment newcomer = book.Cast.StateOf(CarriedRole(workflow, "3"))!.Assignment!;
        CastAssignment carried = book.Cast.StateOf(CarriedRole(workflow, "2"))!.Assignment!;
        Assert.Equal(HintVoice, newcomer.Voice);
        Assert.NotEqual(HintVoice, carried.Voice);
        Assert.NotEqual(newcomer.Voice, carried.Voice);
        Assert.Equal(HintVoice, book.CarriedCast!.AutomaticHints["2"]);
    }

    [Fact]
    public void Carried_hints_survive_a_later_round_that_changes_another_character()
    {
        var banned = new HashSet<VoiceReference>();
        BookWorkflow workflow = CarriedWorkflow(
            CarriedAnalysis(
                CarriedCharacterRow("2", "Tom", passageCount: 4),
                CarriedCharacterRow("3", "Amy", pronouns: """{"she":1}""")),
            CarriedSource(CarriedAutomatic("1", HintVoice)),
            excludedVoices: () => banned);

        workflow.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(HintVoice, CarriedAssignmentOf(workflow, "2")!.Voice);
        VoiceReference spareVoice = CarriedAssignmentOf(workflow, "3")!.Voice;
        Assert.NotEqual(HintVoice, spareVoice);
        Assert.Equal(1, workflow.ReadSnapshot().Cast.Round);

        banned.Add(spareVoice);
        workflow.Randomize(new CastingChoices(AllAccents));

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(2, book.Cast.Round);
        Assert.Equal(HintVoice, book.Cast.StateOf(CarriedRole(workflow, "2"))!.Assignment!.Voice);
        Assert.NotEqual(spareVoice, book.Cast.StateOf(CarriedRole(workflow, "3"))!.Assignment!.Voice);
        Assert.Equal(HintVoice, book.CarriedCast!.AutomaticHints["2"]);
    }

    [Fact]
    public void A_manual_assignment_never_moves_and_a_static_voice_is_never_placed()
    {
        BookWorkflow workflow = CarriedWorkflow(
            CarriedAnalysis(
                CarriedCharacterRow("2", "Tom"),
                CarriedCharacterRow("3", "New", passageCount: 5, pronouns: """{"he":2}""")),
            CarriedSource(CarriedAutomatic("1", HintVoice)));

        workflow.AssignVoice(CarriedRole(workflow, "3"), FirstFemale, CastingChoices.None);
        CastAssignment manual = CarriedAssignmentOf(workflow, "3")!;
        Assert.Equal(new CastAssignment(FirstFemale, VoiceProvenance.Manual), manual);

        workflow.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(manual, CarriedAssignmentOf(workflow, "3"));

        workflow.AssignVoice(CarriedFixedRole(workflow, CastRoleKind.Narrator), HintVoice, CastingChoices.None);
        workflow.Randomize(new CastingChoices(AllAccents));

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(HintVoice, VoiceProvenance.Manual),
            book.Cast.StateOf(CarriedFixedRole(workflow, CastRoleKind.Narrator))!.Assignment);
        Assert.Equal(manual, book.Cast.StateOf(CarriedRole(workflow, "3"))!.Assignment);
        VoiceReference[] characterVoices =
        [
            .. book.Cast.RoleStates
                .Where(state => state.Role.Kind == CastRoleKind.Character && state.Assignment is not null)
                .Select(state => state.Assignment!.Voice),
        ];
        Assert.DoesNotContain(HintVoice, characterVoices);
    }

    [Fact]
    public void A_lower_count_character_never_takes_a_carried_hint_from_its_higher_count_holder()
    {
        // Round 1's ordinary ranking puts the hint first for the lower-count row too, so the
        // only force keeping the hint on its higher-count holder is the hint rule itself.
        BookWorkflow workflow = CarriedWorkflow(
            CarriedAnalysis(
                CarriedCharacterRow("2", "Tom", passageCount: 5),
                CarriedCharacterRow("3", "New", passageCount: 4)),
            CarriedSource(CarriedAutomatic("1", HintVoice)),
            fixtureCatalog: TwoVoiceCatalog());

        Assert.Equal(HintVoice, CarriedAssignmentOf(workflow, "2")!.Voice);

        workflow.Randomize(new CastingChoices(AllAccents));

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(HintVoice, book.Cast.StateOf(CarriedRole(workflow, "2"))!.Assignment!.Voice);
        Assert.NotEqual(HintVoice, book.Cast.StateOf(CarriedRole(workflow, "3"))!.Assignment!.Voice);
        Assert.Equal(HintVoice, book.CarriedCast!.AutomaticHints["2"]);
    }

    [Fact]
    public void The_same_inputs_produce_the_same_offer_and_the_same_cast()
    {
        string analysisJson = CarriedAnalysis(
            CarriedCharacterRow("2", "Tom", passageCount: 4),
            CarriedCharacterRow("3", "Amy", pronouns: """{"she":1}"""));
        BookWorkflow first = CarriedWorkflow(analysisJson, CarriedSource(CarriedAutomatic("1", HintVoice)));
        BookWorkflow twin = CarriedWorkflow(analysisJson, CarriedSource(CarriedAutomatic("1", HintVoice)));

        RandomizeOffer offer = first.PreviewRandomize(new CastingChoices(AllAccents))!;
        RandomizeOffer repeated = first.PreviewRandomize(new CastingChoices(AllAccents))!;
        RandomizeOffer fromTwin = twin.PreviewRandomize(new CastingChoices(AllAccents))!;

        Assert.True(offer.Changes);
        Assert.Equal(offer.Changes, repeated.Changes);
        Assert.Equal(offer.Changes, fromTwin.Changes);
        Assert.Equal(offer.Plan.FilledCount, repeated.Plan.FilledCount);
        Assert.Equal(offer.Plan.FilledCount, fromTwin.Plan.FilledCount);
        Assert.Equal(CarriedPlannedRoles(offer), CarriedPlannedRoles(repeated));
        Assert.Equal(CarriedPlannedRoles(offer), CarriedPlannedRoles(fromTwin));
        Assert.Equal(0, first.ReadSnapshot().Cast.Round);

        first.Randomize(new CastingChoices(AllAccents));
        twin.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(CarriedCastVoices(first), CarriedCastVoices(twin));
    }

    [Fact]
    public void A_fresh_analysis_clears_the_hints_and_stops_forcing_the_old_voice()
    {
        string analysisJson = CarriedAnalysis(
            CarriedCharacterRow("2", "Tom", passageCount: 4),
            CarriedCharacterRow("3", "Amy", pronouns: """{"she":1}"""));
        BookWorkflow workflow = CarriedWorkflow(analysisJson, CarriedSource(CarriedAutomatic("1", HintVoice)));

        workflow.Randomize(new CastingChoices(AllAccents));

        string[] hintedCast = CarriedCastVoices(workflow);
        Assert.Equal(HintVoice, CarriedAssignmentOf(workflow, "2")!.Voice);
        Assert.NotNull(workflow.ReadSnapshot().CarriedCast);

        string otherDirectory = WorkPaths.NewCaseDirectory("autocast-carried-fresh");
        string otherEpub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello again.\"")
            .Build(otherDirectory, "fresh.epub");
        workflow.Import(otherEpub);
        Assert.Null(workflow.ReadSnapshot().CarriedCast);
        workflow.Analyze();
        Assert.Null(workflow.ReadSnapshot().CarriedCast);

        AssignCarriedStaticRows(workflow);
        workflow.Randomize(new CastingChoices(AllAccents));

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Null(book.CarriedCast);
        Assert.NotEqual(HintVoice, book.Cast.StateOf(CarriedRole(workflow, "2"))!.Assignment!.Voice);
        Assert.NotEqual(hintedCast, CarriedCastVoices(workflow));
    }

    /// <summary>
    /// One workflow over a canned analysis and a scripted catalog: the four static rows are
    /// assigned by hand first, the picked carry-over source is attached to the conversion, and a
    /// successful analysis applies it. No bundled worker runs, because the analysis is canned.
    /// </summary>
    private static BookWorkflow CarriedWorkflow(
        string analysisJson,
        CarryOverSource? source = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        TtsCatalogResult? fixtureCatalog = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-carried");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        int conversion = 0;
        BookWorkflow workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => $"{CarriedConversionId}-{++conversion}",
            (_, _, _, _) => AnalysisResult.FromJson(analysisJson, "inline"),
            providers: ScriptedProviderDescriptions.CastingRegistry(
                new ScriptedProvider(fixtureCatalog ?? CarriedCatalog(), CarriedNoSynthesis)),
            excludedVoices: excludedVoices);
        workflow.RefreshCatalog(CancellationToken.None);
        AssignCarriedStaticRows(workflow);
        if (source is not null)
            workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);
        workflow.Analyze();
        return workflow;
    }

    private static void AssignCarriedStaticRows(BookWorkflow workflow)
    {
        workflow.AssignVoice(CarriedFixedRole(workflow, CastRoleKind.Narrator), NarratorVoice, CastingChoices.None);
        workflow.AssignVoice(CarriedFixedRole(workflow, CastRoleKind.UnknownSpeaker), UnknownVoice, CastingChoices.None);
        workflow.AssignVoice(
            CarriedFixedRole(workflow, CastRoleKind.FallbackFemale),
            new VoiceReference(CarriedOfflineId, ScriptedProviderDescriptions.FemaleFallbackVoice),
            CastingChoices.None);
        workflow.AssignVoice(
            CarriedFixedRole(workflow, CastRoleKind.FallbackMale),
            new VoiceReference(CarriedOfflineId, ScriptedProviderDescriptions.MaleFallbackVoice),
            CastingChoices.None);
    }

    /// <summary>
    /// The scripted catalog: one male voice, which is also the hint and the newcomer's whole
    /// eligible pool, and two female voices, which an unrestricted character may still use.
    /// </summary>
    private static TtsCatalogResult CarriedCatalog() => new(
        [
            CarriedRecord(HintVoice.VoiceId, VoiceGender.Male),
            CarriedRecord(FirstFemale.VoiceId, VoiceGender.Female),
            CarriedRecord(SecondFemale.VoiceId, VoiceGender.Female),
            CarriedRecord(NarratorVoice.VoiceId, VoiceGender.Male),
            CarriedRecord(UnknownVoice.VoiceId, VoiceGender.Male),
        ],
        "fixture-catalog-carried",
        DateTimeOffset.UnixEpoch);
    /// <summary>
    /// The two-voice catalog for the hint-steal test: the hint and one spare voice, both in the
    /// eligible pool, so the lower-count row's only force toward the hint is the ranking.
    /// </summary>
    private static TtsCatalogResult TwoVoiceCatalog() => new(
        [
            CarriedRecord(HintVoice.VoiceId, VoiceGender.Male),
            CarriedRecord(FirstFemale.VoiceId, VoiceGender.Female),
            CarriedRecord(NarratorVoice.VoiceId, VoiceGender.Male),
            CarriedRecord(UnknownVoice.VoiceId, VoiceGender.Male),
        ],
        "fixture-catalog-carried-twovoice",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord CarriedRecord(string voiceId, VoiceGender gender) => new(
        new VoiceReference(CarriedEdgeId, voiceId),
        BuiltIn: true,
        voiceId,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog-carried",
        Available: true,
        ProblemReason: null,
        Multilingual: false);

    private static TtsSynthesisResult CarriedNoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A casting test never synthesizes.");

    private static CarryOverSource CarriedSource(params CarriedAssignment[] assignments) =>
        new(
            "carried.json",
            [new CarriedCharacter("1", "Tom", [], "Unrestricted", 1)],
            assignments);

    private static CarriedAssignment CarriedAutomatic(string role, VoiceReference voice) =>
        new(role, null, voice.Provider, voice.VoiceId, "automatic");

    private static string CarriedAnalysis(params string[] rows) =>
        "{\"characters\":[" + string.Join(",", rows) + "]}";

    private static string CarriedCharacterRow(
        string id, string name, int passageCount = 1, string pronouns = "{}") =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"pronouns":{{pronouns}},"spans":[]}
        """;

    private static CastRole CarriedFixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    private static CastRole CarriedRole(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastAssignment? CarriedAssignmentOf(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.StateOf(CarriedRole(workflow, characterId))?.Assignment;

    private static string[] CarriedPlannedRoles(RandomizeOffer offer) =>
        [.. offer.Plan.Filled.Select(role => $"{role.Kind}:{role.RoleKey}")];

    private static string[] CarriedCastVoices(BookWorkflow workflow) =>
        [.. workflow.ReadSnapshot().Cast.RoleStates
            .Select(state => $"{state.Role.RoleKey}={state.Assignment?.Voice.VoiceId ?? "unassigned"}")];
}
