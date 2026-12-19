using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Automatic casting at the public BookWorkflow seam over the real fixture workers: the
/// deterministic pass that fills only the characters without a manual voice, and only once all
/// four static roles hold a manual voice. Characters are allocated by a priority-ordered maximum
/// matching over the unused eligible voices, and an unmatched character takes the least-used
/// eligible voice, so a repeated voice begins only after the unused ones are exhausted. A static
/// role's voice is reserved, a banned or multilingual voice is never chosen, and automatic
/// choices never synthesize, never start a conversion, and never reserve against a later manual
/// decision.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed partial class AutomaticCastingTests
{
    // The writer-fixture book (booknlp_output_proximity): Abel (he/his → male), Baker
    // (she/her → female), Charlie (absent evidence → unrestricted). Chapter 1 dialogue turns:
    // Abel Baker Charlie; chapter 2: Abel Unknown Baker. Two dialogue passages each for Abel
    // and Baker, one for Charlie, so the pass processes Baker, Abel, then Charlie.
    private const string DialogueChapter1Body =
        "Abel said, \"Alpha one.\" Baker said, \"Bravo two.\" \"Charlie three,\" said Charlie.";
    private const string DialogueChapter2Body =
        "Abel spoke, \"Delta one.\" The wind muttered, \"Unknown words.\" Baker replied, \"Echo two.\"";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Natasha = new("edge", "en-AU-NatashaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);

    private static readonly AccentSelection UkOnly = new(false, true, false);
    private static readonly AccentSelection UsOnly = new(true, false, false);
    private static readonly AccentSelection OtherOnly = new(false, false, true);
    private static readonly AccentSelection UkAndOther = new(false, true, true);
    private static readonly AccentSelection AllAccents = new(true, true, true);

    private static string DialogueEpub(string caseDirectory, string fileName = "dialogue.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", DialogueChapter1Body)
            .AddChapter("Text/ch02.xhtml", DialogueChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);
    }

    /// <summary>
    /// The workflow every test in this class starts from: the real fixture worker plus the two
    /// providers a complete cast needs, with the catalog read once.
    /// </summary>
    private static BookWorkflow CastingWorkflow(
        string caseDirectory, Func<IReadOnlySet<VoiceReference>>? excludedVoices = null)
    {
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))),
            excludedVoices);
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    /// <summary>
    /// Assigns the four fixed rows so automatic casting and readiness speak about the characters
    /// alone. The narrator and the unknown speaker take Edge voices that leave the male and female
    /// pools for the characters untouched; the fallback rows take their own gendered Phonon voices.
    /// </summary>
    private static void AssignFixedRows(BookWorkflow workflow)
    {
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), NoGender, CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback, CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback, CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Katja, CastingChoices.None);
    }

    private static CastRole FixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    private static BookWorkflow AnalyzedWorkflow(
        string caseDirectory, string epubPath, string fixtureDirectory, TtsProviderRegistry? providers = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            epubPath,
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze(fixtureDirectory, job, cancellation, progress),
            dataRoot,
            () => "44444444-4444-4444-4444-444444444444",
            providers: providers,
            excludedVoices: excludedVoices);
        return workflow;
    }

    private static CastRole Role(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static string[] WorkflowCastVector(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))?.Assignment is { } assignment
                ? (id, (VoiceReference?)assignment.Voice)
                : (id, null))
            .Select(entry => $"{entry.id}={entry.Item2?.VoiceId ?? "unassigned"}")
            .ToArray();

    private static CastAssignment[] AssignmentsOfRecords(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))?.Assignment!).ToArray();

    private static string[] CastVector(BookWorkflow workflow) =>
        workflow.ReadSnapshot().Cast.RoleStates
            .Select(state => $"{state.Role.RoleKey}={state.Assignment?.Voice.VoiceId ?? "unassigned"}")
            .ToArray();

    private static string[] PlannedRoles(RandomizeOffer offer) =>
        offer.Plan.Filled.Select(role => $"{role.Kind}:{role.RoleKey}").ToArray();

    private static string[] PlanVoices(AutomaticCasting.CastingPlan plan) =>
        plan.Filled.Select(entry => $"{entry.Role.RoleKey}={entry.Voice.Provider}/{entry.Voice.VoiceId}").ToArray();

    private static VoiceReference[] OrdinaryVoices(BookWorkflow workflow) => workflow.ReadSnapshot().Cast.RoleStates
        .Where(state => !CastingEligibility.IsFallbackRole(state.Role) && state.Assignment is not null)
        .Select(state => state.Assignment!.Voice)
        .ToArray();

    private static VoiceCatalogRecord CatalogRecord(
        string provider, string voiceId, VoiceGender gender, bool multilingual = false) => new(
            new VoiceReference(provider, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            gender,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null,
            Multilingual: multilingual);

    private static AutomaticCasting.CastingPlan Plan(
        BookWorkflow workflow,
        IReadOnlyList<CastRole> candidates,
        TtsCatalogResult catalog,
        int round = 1,
        IReadOnlySet<VoiceReference>? banned = null,
        IReadOnlySet<VoiceReference>? reserved = null,
        IReadOnlyDictionary<string, CastAssignment>? assignments = null,
        IReadOnlyDictionary<string, VoiceReference>? hints = null) =>
        AutomaticCasting.Plan(
            workflow.ReadSnapshot().Analysis!,
            candidates,
            assignments ?? new Dictionary<string, CastAssignment>(),
            catalog,
            new CastingPass(
                AllAccents,
                banned ?? new HashSet<VoiceReference>(),
                ExcludedProviders: null,
                round,
                hints ?? new Dictionary<string, VoiceReference>(),
                reserved ?? new HashSet<VoiceReference>()));

    private static ConfigDocument BannedDocument(string appDirectory, params VoiceReference[] banned) =>
        new(TestSettings.Config(appDirectory) with
        {
            Voices =
            [
                .. banned.Select(voice => new VoicePreference(voice.Provider, voice.VoiceId, Banned: true, Note: null)),
            ],
        }, appDirectory);

    /// <summary>
    /// The offline cast with dedicated fallback voices and one voice per speaking role: the female
    /// pool holds exactly the voice a ban can remove.
    /// </summary>
    private static BookWorkflow OfflineWorkflow(string caseDirectory, ConfigDocument document)
    {
        var offline = ScriptedProviderDescriptions.OfflineCastingProvider(ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male),
            ("narrator-voice", VoiceGender.Male),
            ("unknown-voice", VoiceGender.Male),
            ("abel-voice", VoiceGender.Male),
            ("baker-voice", VoiceGender.Female),
            ("charlie-voice", VoiceGender.Male),
            ("spare-voice", VoiceGender.Male)));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(offline), () => document.BannedReferences);
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    private static void AssignOfflineFixedRows(BookWorkflow workflow)
    {
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), new VoiceReference("phonon", "narrator-voice"), CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), new VoiceReference("phonon", "unknown-voice"), CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback, CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback, CastingChoices.None);
    }

    [Fact]
    public void A_banned_voice_is_never_chosen_even_when_it_is_the_only_gender_match()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-banned-only");
        var bannedVoice = new VoiceReference("phonon", "baker-voice");
        ConfigDocument document = BannedDocument(caseDirectory, bannedVoice);
        BookWorkflow workflow = OfflineWorkflow(caseDirectory, document);
        AssignOfflineFixedRows(workflow);

        AutoCastResult result = workflow.Randomize(
            new CastingChoices(AllAccents) { Banned = document.BannedReferences });

        Assert.Equal(1, result.BlockedCount);
        CastRoleState baker = Assert.IsType<CastRoleState>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2")));
        Assert.Null(baker.Assignment);
        Assert.Contains("multilingual and banned voices", baker.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Manual_assignment_to_a_banned_voice_still_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-manual-banned");
        ConfigDocument document = BannedDocument(caseDirectory, Aria);
        BookWorkflow workflow = CastingWorkflow(caseDirectory, () => document.BannedReferences);

        workflow.AssignVoice(Role(workflow, "2"), Aria, CastingChoices.None);

        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
    }

    [Fact]
    public void Manual_assignment_to_a_multilingual_voice_still_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-manual-multilingual");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            ScriptedProviderDescriptions.CastingRegistry(
                new EdgeProvider(EdgeFixtureSupport.Options("catalog-personas"))));
        workflow.RefreshCatalog(CancellationToken.None);
        VoiceCatalogRecord multilingual = workflow.ReadSnapshot().Catalog!.Records.Single(record => record.Multilingual);

        workflow.AssignVoice(Role(workflow, "2"), multilingual.Reference, CastingChoices.None);

        Assert.Equal(new CastAssignment(multilingual.Reference, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
    }

    [Fact]
    public void A_ban_added_after_an_automatic_assignment_leaves_it_in_place_until_randomize()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-ban-after-assignment");
        ConfigDocument document = BannedDocument(caseDirectory);
        BookWorkflow workflow = OfflineWorkflow(caseDirectory, document);
        AssignOfflineFixedRows(workflow);
        workflow.Randomize(new CastingChoices(AllAccents));
        CastAssignment chosen = Assert.IsType<CastAssignment>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(VoiceProvenance.Automatic, chosen.Provenance);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);

        document.SetBanned(chosen.Voice, true);

        CastSnapshot afterBan = workflow.ReadSnapshot().Cast;
        Assert.Equal(chosen, afterBan.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.True(afterBan.Readiness.Complete);

        workflow.Randomize(new CastingChoices(AllAccents) { Banned = document.BannedReferences });

        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
    }

    [Fact]
    public void The_repair_pass_skips_a_banned_voice_when_relocating_a_displaced_automatic_holder()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-repair-banned");
        ConfigDocument document = BannedDocument(caseDirectory);
        BookWorkflow workflow = CastingWorkflow(caseDirectory, () => document.BannedReferences);
        AssignFixedRows(workflow);
        workflow.Randomize(new CastingChoices(AllAccents));
        VoiceReference taken = Assert.IsType<CastAssignment>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment).Voice;
        foreach (VoiceCatalogRecord record in workflow.ReadSnapshot().Cast.Catalog!.Records)
        {
            if (record.Gender == VoiceGender.Female)
                document.SetBanned(record.Reference, true);
        }

        workflow.AssignVoice(
            Role(workflow, "1"),
            taken,
            new CastingChoices(AllAccents) { Banned = document.BannedReferences });

        CastRoleState baker = Assert.IsType<CastRoleState>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2")));
        Assert.Null(baker.Assignment);
        Assert.Contains("multilingual and banned voices", baker.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Randomize_refuses_and_preview_is_null_while_a_static_role_holds_no_manual_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-static-gate");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), NoGender, CastingChoices.None);

        ArgumentException refusal = Assert.Throws<ArgumentException>(() => workflow.Randomize(new CastingChoices(AllAccents)));
        Assert.Contains("Fallback female", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Fallback male", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Unknown speaker", refusal.Message, StringComparison.Ordinal);
        Assert.Null(workflow.PreviewRandomize(new CastingChoices(AllAccents)));
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);
    }

    [Fact]
    public void One_randomize_pass_fills_every_character_and_leaves_the_static_rows_alone()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-whole-cast");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);

        AutoCastResult result = workflow.Randomize(new CastingChoices(AllAccents));

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(7, cast.Roles.Count);
        Assert.Equal(0, result.BlockedCount);
        Assert.Equal(3, result.FilledCount);
        Assert.Equal(1, cast.Round);
        Assert.All(cast.RoleStates.Where(state => state.Role.Kind == CastRoleKind.Character), state =>
        {
            Assert.NotNull(state.Assignment);
            Assert.Equal(VoiceProvenance.Automatic, state.Assignment!.Provenance);
        });
        Assert.Equal(new CastAssignment(NoGender, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.Narrator))?.Assignment);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.UnknownSpeaker))?.Assignment);
        Assert.Equal(FemaleFallback, cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment?.Voice);
        Assert.Equal(MaleFallback, cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackMale))?.Assignment?.Voice);
    }

    [Fact]
    public void Characters_take_distinct_unused_voices_before_any_voice_repeats()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-distinct");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);

        AutoCastResult result = workflow.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(3, result.FilledCount);
        VoiceReference[] chosen = AssignmentsOfRecords(workflow, ["1", "2", "3"]).Select(a => a.Voice).ToArray();
        Assert.Equal(chosen.Length, chosen.Distinct().Count());
        Assert.DoesNotContain(chosen, voice =>
            voice == FemaleFallback || voice == MaleFallback || voice == NoGender || voice == Katja);
    }

    [Fact]
    public void Manual_choices_never_move_across_randomize_presses()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-keeps-manual");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.AssignVoice(Role(workflow, "2"), Aria, CastingChoices.None);

        workflow.Randomize(new CastingChoices(AllAccents));
        workflow.Randomize(new CastingChoices(AllAccents));

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(2, cast.Round);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(NoGender, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.Narrator))?.Assignment);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.UnknownSpeaker))?.Assignment);
        Assert.Equal(new CastAssignment(FemaleFallback, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Equal(new CastAssignment(MaleFallback, VoiceProvenance.Manual),
            cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackMale))?.Assignment);
    }

    [Fact]
    public void A_pass_that_changes_nothing_opens_no_round()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-no-change");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.AssignVoice(Role(workflow, "1"), Aria, CastingChoices.None);
        workflow.AssignVoice(Role(workflow, "2"), Ryan, CastingChoices.None);
        workflow.AssignVoice(Role(workflow, "3"), Natasha, CastingChoices.None);

        AutoCastResult result = workflow.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);
    }

    [Fact]
    public void A_second_press_opens_a_new_round_that_genuinely_recasts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-new-round");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);

        workflow.Randomize(new CastingChoices(AllAccents));
        string[] first = CastVector(workflow);
        workflow.Randomize(new CastingChoices(AllAccents));

        Assert.Equal(2, workflow.ReadSnapshot().Cast.Round);
        Assert.NotEqual(first, CastVector(workflow));
    }

    [Fact]
    public void The_same_round_over_the_same_inputs_reproduces_the_offer_and_the_plan()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-same-round");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);

        RandomizeOffer first = workflow.PreviewRandomize(new CastingChoices(AllAccents))!;
        RandomizeOffer second = workflow.PreviewRandomize(new CastingChoices(AllAccents))!;

        Assert.True(first.Changes);
        Assert.True(second.Changes);
        Assert.Equal(PlannedRoles(first), PlannedRoles(second));
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);

        BookSnapshot book = workflow.ReadSnapshot();
        IReadOnlyList<CastRole> candidates = [.. book.Cast.Roles.Where(role => role.Kind == CastRoleKind.Character)];
        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            book.Analysis!, candidates, new Dictionary<string, CastAssignment>(), book.Cast.Catalog,
            new CastingPass(
                AllAccents,
                new HashSet<VoiceReference>(),
                ExcludedProviders: null,
                4,
                new Dictionary<string, VoiceReference>(),
                new HashSet<VoiceReference> { NoGender, Katja, FemaleFallback, MaleFallback }));
        AutomaticCasting.CastingPlan again = AutomaticCasting.Plan(
            book.Analysis!, candidates, new Dictionary<string, CastAssignment>(), book.Cast.Catalog,
            new CastingPass(
                AllAccents,
                new HashSet<VoiceReference>(),
                ExcludedProviders: null,
                4,
                new Dictionary<string, VoiceReference>(),
                new HashSet<VoiceReference> { NoGender, Katja, FemaleFallback, MaleFallback }));

        Assert.Equal(PlanVoices(plan), PlanVoices(again));
        Assert.Equal(3, plan.Filled.Count);
    }
}
