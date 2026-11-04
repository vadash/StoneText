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
/// deterministic pass that fills only the characters without a manual voice. A voice any role
/// already holds is never offered again, so a pass either takes an unused voice or blocks the
/// role with a reason and its three remedies. Automatic choices never synthesize, never start a
/// conversion, and never reserve against a later manual decision.
/// </summary>
[Collection("WorkerProcesses")]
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
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), NoGender);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Katja);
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
            (job, cancellation, progress) => AnalysisFixtures.FixtureAnalyze(fixtureDirectory, job, cancellation, progress),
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

    private static VoiceReference[] AssignmentsOf(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))!.Assignment!.Voice).ToArray();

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
        .Where(state => !VoiceAssignability.IsFallbackRole(state.Role) && state.Assignment is not null)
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

    private static ConfigDocument BannedDocument(string appDirectory, params VoiceReference[] banned) =>
        new(TestSettings.Config(appDirectory) with
        {
            Voices =
            [
                .. banned.Select(voice => new VoicePreference(voice.Provider, voice.VoiceId, Banned: true, Note: null)),
            ],
        }, appDirectory);

    /// <summary>
    /// The offline cast with one female voice: no fallback voice is reserved because the offline
    /// provider requires none, so the female pool holds exactly the voice a ban can remove.
    /// </summary>
    private static BookWorkflow OfflineWorkflow(string caseDirectory, ConfigDocument document)
    {
        var offline = ScriptedProviderDescriptions.OfflineCastingProvider(ScriptedProviderDescriptions.OfflineVoices(
            ("narrator-voice", VoiceGender.Male),
            ("unknown-voice", VoiceGender.Male),
            ("abel-voice", VoiceGender.Male),
            ("baker-voice", VoiceGender.Female),
            ("charlie-voice", VoiceGender.Male)));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(offline), () => document.BannedReferences);
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    [Fact]
    public void A_multilingual_voice_is_never_chosen_even_when_it_is_the_only_gender_match()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-multilingual-only");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var catalog = new TtsCatalogResult(
            [CatalogRecord("edge", "en-US-OnlyFemaleMultilingualNeural", VoiceGender.Female, multilingual: true)],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);

        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            workflow.ReadSnapshot().Analysis!,
            [Role(workflow, "2")],
            new Dictionary<string, CastAssignment>(),
            catalog,
            AllAccents,
            round: 1,
            banned: new HashSet<VoiceReference>());

        Assert.Empty(plan.Filled);
        AutoCastBlock block = Assert.Single(plan.Blocked);
        Assert.Contains("multilingual and banned voices", block.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_banned_voice_is_never_chosen_even_when_it_is_the_only_gender_match()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-banned-only");
        var bannedVoice = new VoiceReference("phonon", "baker-voice");
        ConfigDocument document = BannedDocument(caseDirectory, bannedVoice);
        BookWorkflow workflow = OfflineWorkflow(caseDirectory, document);

        AutoCastResult result = workflow.Randomize(AllAccents);

        Assert.Equal(1, result.BlockedCount);
        CastRoleState baker = Assert.IsType<CastRoleState>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2")));
        Assert.Null(baker.Assignment);
        Assert.Contains("multilingual and banned voices", baker.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_banned_fallback_voice_is_not_reserved()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-banned-fallback");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        CastRole[] rows = [.. workflow.ReadSnapshot().Cast.Roles.Where(VoiceAssignability.IsFallbackRole)];
        var femaleFallback = new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
        var maleFallback = new VoiceReference("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                CatalogRecord("phonon", ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var providers = new TtsProviderRegistry(ScriptedProviderDescriptions.OfflineCastingProvider(catalog));

        AutomaticCasting.CastingPlan plan = AutomaticCasting.PlanFallbacks(
            rows,
            new Dictionary<string, CastAssignment>(),
            catalog,
            round: 1,
            providers,
            banned: new HashSet<VoiceReference> { femaleFallback });

        Assert.DoesNotContain(plan.Filled, entry => entry.Voice == femaleFallback);
        Assert.Contains(plan.Filled, entry => entry.Voice == maleFallback);
        Assert.Contains(plan.Blocked, block =>
            block.Reason.Contains("multilingual and banned voices", StringComparison.Ordinal));
    }

    [Fact]
    public void Manual_assignment_to_a_banned_voice_still_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-manual-banned");
        ConfigDocument document = BannedDocument(caseDirectory, Aria);
        BookWorkflow workflow = CastingWorkflow(caseDirectory, () => document.BannedReferences);

        workflow.AssignVoice(Role(workflow, "2"), Aria);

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

        workflow.AssignVoice(Role(workflow, "2"), multilingual.Reference);

        Assert.Equal(new CastAssignment(multilingual.Reference, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
    }

    [Fact]
    public void A_ban_added_after_an_automatic_assignment_leaves_it_in_place_until_randomize()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-ban-after-assignment");
        ConfigDocument document = BannedDocument(caseDirectory);
        BookWorkflow workflow = OfflineWorkflow(caseDirectory, document);
        workflow.Randomize(AllAccents);
        CastAssignment chosen = Assert.IsType<CastAssignment>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(VoiceProvenance.Automatic, chosen.Provenance);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);

        document.SetBanned(chosen.Voice, true);

        CastSnapshot afterBan = workflow.ReadSnapshot().Cast;
        Assert.Equal(chosen, afterBan.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.True(afterBan.Readiness.Complete);

        workflow.Randomize(AllAccents);

        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
    }

    [Fact]
    public void The_repair_pass_skips_a_banned_voice_when_relocating_a_displaced_automatic_holder()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-repair-banned");
        ConfigDocument document = BannedDocument(caseDirectory);
        BookWorkflow workflow = CastingWorkflow(caseDirectory, () => document.BannedReferences);
        AssignFixedRows(workflow);
        workflow.Randomize(AllAccents);
        VoiceReference taken = Assert.IsType<CastAssignment>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment).Voice;
        foreach (VoiceCatalogRecord record in workflow.ReadSnapshot().Cast.Catalog!.Records)
        {
            if (record.Gender == VoiceGender.Female)
                document.SetBanned(record.Reference, true);
        }

        workflow.AssignVoice(Role(workflow, "1"), taken);

        CastRoleState baker = Assert.IsType<CastRoleState>(
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2")));
        Assert.Null(baker.Assignment);
        Assert.Contains("multilingual and banned voices", baker.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void One_randomize_pass_fills_every_role_without_a_manual_choice_and_opens_round_one()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-whole-cast");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);

        AutoCastResult result = workflow.Randomize(AllAccents);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(7, cast.Roles.Count);
        Assert.Equal(0, result.BlockedCount);
        Assert.Equal(7, result.FilledCount);
        Assert.Equal(1, cast.Round);
        Assert.All(cast.RoleStates, state =>
        {
            Assert.NotNull(state.Assignment);
            Assert.Equal(VoiceProvenance.Automatic, state.Assignment!.Provenance);
        });
        VoiceReference[] ordinary = OrdinaryVoices(workflow);
        Assert.Equal(5, ordinary.Length);
        Assert.Equal(ordinary.Length, ordinary.Distinct().Count());
        Assert.Equal(FemaleFallback, cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment?.Voice);
        Assert.Equal(MaleFallback, cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackMale))?.Assignment?.Voice);
    }

    [Fact]
    public void Fallback_rows_join_only_when_a_participating_provider_requires_fallback_voices()
    {
        string edgeDirectory = WorkPaths.NewCaseDirectory("randomize-fallback-required");
        BookWorkflow edge = CastingWorkflow(edgeDirectory);

        edge.Randomize(AllAccents);

        CastSnapshot edgeCast = edge.ReadSnapshot().Cast;
        Assert.Equal(new CastAssignment(FemaleFallback, VoiceProvenance.Automatic),
            edgeCast.StateOf(FixedRole(edge, CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Equal(new CastAssignment(MaleFallback, VoiceProvenance.Automatic),
            edgeCast.StateOf(FixedRole(edge, CastRoleKind.FallbackMale))?.Assignment);
        Assert.True(edgeCast.Readiness.Complete, Describe(edge));

        string offlineDirectory = WorkPaths.NewCaseDirectory("randomize-fallback-unneeded");
        var offline = ScriptedProviderDescriptions.OfflineCastingProvider(ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male),
            ("narrator-voice", VoiceGender.Male),
            ("unknown-voice", VoiceGender.Male),
            ("abel-voice", VoiceGender.Male),
            ("baker-voice", VoiceGender.Female),
            ("charlie-voice", VoiceGender.Male)));
        BookWorkflow workflow = AnalyzedWorkflow(
            offlineDirectory, DialogueEpub(offlineDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(offline));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Randomize(AllAccents);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Null(cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Null(cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackMale))?.Assignment);
        Assert.True(cast.Readiness.Complete, Describe(workflow));
    }

    [Fact]
    public void Manual_choices_never_move_across_randomize_presses()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-keeps-manual");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.AssignVoice(Role(workflow, "2"), Aria);

        workflow.Randomize(AllAccents);
        workflow.Randomize(AllAccents);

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
    public void A_second_press_opens_a_new_round_that_genuinely_recasts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-new-round");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);

        workflow.Randomize(AllAccents);
        string[] first = CastVector(workflow);
        workflow.Randomize(AllAccents);

        Assert.Equal(2, workflow.ReadSnapshot().Cast.Round);
        Assert.NotEqual(first, CastVector(workflow));
    }

    [Fact]
    public void The_same_round_over_the_same_inputs_reproduces_the_offer_and_the_plan()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-same-round");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);

        RandomizeOffer first = workflow.PreviewRandomize(AllAccents)!;
        RandomizeOffer second = workflow.PreviewRandomize(AllAccents)!;

        Assert.True(first.Changes);
        Assert.True(second.Changes);
        Assert.Equal(PlannedRoles(first), PlannedRoles(second));
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);

        BookSnapshot book = workflow.ReadSnapshot();
        IReadOnlyList<CastRole> candidates = [.. book.Cast.Roles.Where(role => !VoiceAssignability.IsFallbackRole(role))];
        var assignments = new Dictionary<string, CastAssignment>();
        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            book.Analysis!, candidates, assignments, book.Cast.Catalog, AllAccents, round: 4,
            banned: new HashSet<VoiceReference>());
        AutomaticCasting.CastingPlan again = AutomaticCasting.Plan(
            book.Analysis!, candidates, assignments, book.Cast.Catalog, AllAccents, round: 4,
            banned: new HashSet<VoiceReference>());

        Assert.Equal(PlanVoices(plan), PlanVoices(again));
        Assert.Equal(5, plan.Filled.Count);
    }
}
