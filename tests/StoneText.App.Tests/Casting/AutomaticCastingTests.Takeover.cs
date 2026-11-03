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
/// Automatic casting against the rest of the cast: which voices are already spoken for, what a
/// recast may and may not move, and the readiness the casting produces in each provider mix.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    [Fact]
    public void A_voice_another_role_holds_is_never_chosen_so_the_role_blocks_with_three_remedies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-held-voice");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), NoGender);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Ryan);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);

        // Under UK and other accents the only male voice is Ryan, which the unknown speaker
        // already holds, so nothing else can serve Abel's male preference.
        AutoCastResult result = workflow.Randomize(UkAndOther);

        Assert.True(result.BlockedCount >= 1, Describe(workflow));
        CastRoleState abel = Assert.IsType<CastRoleState>(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1")));
        Assert.Null(abel.Assignment);
        Assert.Contains("the voices already in the cast leave no voice", abel.Problem, StringComparison.Ordinal);
        Assert.Contains("Broaden the accent selection.", abel.Problem, StringComparison.Ordinal);
        Assert.Contains("Change the casting preference.", abel.Problem, StringComparison.Ordinal);
        Assert.Contains("Change a manual voice reservation.", abel.Problem, StringComparison.Ordinal);
        AssertNoVoiceAppearsTwice(workflow);
    }

    [Fact]
    public void A_preview_repeats_its_plan_while_each_press_opens_a_new_round()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-repeat");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);

        RandomizeOffer preview = workflow.PreviewRandomize(AllAccents)!;
        RandomizeOffer repeated = workflow.PreviewRandomize(AllAccents)!;
        Assert.Equal(PlannedRoles(preview), PlannedRoles(repeated));
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);

        workflow.Randomize(AllAccents);
        string[] first = WorkflowCastVector(workflow, ["1", "2", "3"]);
        workflow.Randomize(AllAccents);

        Assert.Equal(2, workflow.ReadSnapshot().Cast.Round);
        Assert.NotEqual(first, WorkflowCastVector(workflow, ["1", "2", "3"]));
        Assert.DoesNotContain("unassigned", string.Join(",", WorkflowCastVector(workflow, ["1", "2", "3"])), StringComparison.Ordinal);
    }

    [Fact]
    public void A_manual_assignment_is_never_touched_and_never_duplicated()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-keeps-manual");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.AssignVoice(Role(workflow, "2"), Aria);

        workflow.Randomize(AllAccents);

        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        AssertNoVoiceAppearsTwice(workflow);
    }

    [Fact]
    public void Taking_a_voice_from_an_automatic_holder_relocates_it_instead_of_stranding_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-relocate");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.Randomize(AllAccents);
        VoiceReference taken = workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))!.Assignment!.Voice;

        workflow.AssignVoice(Role(workflow, "1"), taken);

        // The user's choice is manual; the automatic holder loses the voice but is moved to an
        // unused one by the same pass rules, so a takeover never silently unassigns a character
        // that had a voice.
        Assert.Equal(new CastAssignment(taken, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
        CastRoleState baker = Assert.IsType<CastRoleState>(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2")));
        Assert.NotNull(baker.Assignment);
        Assert.Equal(VoiceProvenance.Automatic, baker.Assignment!.Provenance);
        Assert.NotEqual(taken, baker.Assignment.Voice);
        AssertNoVoiceAppearsTwice(workflow);
    }

    [Fact]
    public void A_fallback_row_voice_is_never_chosen_by_automatic_casting()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-fallback");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);

        workflow.Randomize(AllAccents);

        VoiceReference[] chosen = workflow.ReadSnapshot().Cast.RoleStates
            .Where(state => !IsFallbackRow(workflow, state.Role))
            .Select(state => state.Assignment?.Voice)
            .Where(voice => voice is not null)
            .Select(voice => voice!)
            .ToArray();
        Assert.DoesNotContain(chosen, voice => voice.Provider == "phonon" && voice.VoiceId == ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.DoesNotContain(chosen, voice => voice.Provider == "phonon" && voice.VoiceId == ScriptedProviderDescriptions.MaleFallbackVoice);
        AssertNoVoiceAppearsTwice(workflow);
    }

    [Fact]
    public void An_all_edge_cast_reaches_complete_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-edge-ready");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), NoGender);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);
        workflow.AssignVoice(Role(workflow, "3"), Natasha);
        workflow.AssignVoice(Role(workflow, "2"), Katja);

        AutoCastResult result = workflow.Randomize(AllAccents);

        Assert.Equal(1, result.FilledCount);
        Assert.Equal(0, result.BlockedCount);
        AssertReady(workflow);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
    }

    [Fact]
    public void An_all_phonon_cast_reaches_complete_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-phonon-ready");
        var offline = ScriptedProviderDescriptions.OfflineCastingProvider(ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male),
            ("narrator-voice", VoiceGender.Male),
            ("unknown-voice", VoiceGender.Male),
            ("abel-voice", VoiceGender.Male),
            ("baker-voice", VoiceGender.Female),
            ("charlie-voice", VoiceGender.Male)));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(offline));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), new VoiceReference("phonon", "narrator-voice"));
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), new VoiceReference("phonon", "unknown-voice"));
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);

        AutoCastResult result = workflow.Randomize(AllAccents);

        Assert.Equal(0, result.BlockedCount);
        AssertReady(workflow);
        Assert.All(AssignmentsOfRecords(workflow, ["1", "2", "3"]),
            assignment => Assert.Equal(VoiceProvenance.Automatic, assignment.Provenance));
        // The offline provider demands no fallback voices, but the manual fallback choices stay.
        Assert.Equal(new CastAssignment(FemaleFallback, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Equal(new CastAssignment(MaleFallback, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackMale))?.Assignment);
    }

    [Fact]
    public void A_mixed_cast_reaches_complete_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-mixed-ready");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), NoGender);
        workflow.AssignVoice(Role(workflow, "3"), Natasha);
        workflow.AssignVoice(Role(workflow, "2"), Katja);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);

        workflow.Randomize(AllAccents);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);

        AssertReady(workflow);
    }

    [Fact]
    public void A_failed_refresh_does_not_change_readiness_because_the_kept_catalog_still_holds_the_voices()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-refresh-outage");
        var online = new ScriptedCatalog(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-outage")));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(online, ScriptedProviderDescriptions.OfflineCastingProvider()));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), NoGender);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);
        workflow.AssignVoice(Role(workflow, "1"), Ryan);
        workflow.AssignVoice(Role(workflow, "2"), Katja);
        workflow.AssignVoice(Role(workflow, "3"), Natasha);
        AssertReady(workflow);
        int before = workflow.ReadSnapshot().Cast.Readiness.Problems.Count;

        CatalogRead read = workflow.RefreshCatalog(CancellationToken.None);

        // The failed Edge read keeps its own rows while the offline provider refreshes, so the
        // cast stays exactly as ready as it was.
        Assert.Contains("edge", Assert.Single(read.ProviderProblems), StringComparison.Ordinal);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Equal(before, workflow.ReadSnapshot().Cast.Readiness.Problems.Count);
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
    }

    [Fact]
    public void Without_a_catalog_every_speaker_blocks_and_the_press_opens_no_round()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-no-catalog");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")), ScriptedProviderDescriptions.OfflineCastingProvider()));

        AutoCastResult result = workflow.Randomize(AllAccents);

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(5, result.BlockedCount);
        Assert.All(result.Blocked, block =>
        {
            Assert.Null(workflow.ReadSnapshot().Cast.StateOf(block.Role)?.Assignment);
            Assert.Contains("Refresh the voice catalog.", string.Join(" ", block.Remedies), StringComparison.Ordinal);
        });
        // Nothing was to clear and nothing could be filled, so the press changed nothing: no
        // round opened and no blocked note landed. The roles still read their readiness problem.
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);
        Assert.All(workflow.ReadSnapshot().Cast.RoleStates, state =>
        {
            Assert.Null(state.Assignment);
            Assert.DoesNotContain("No voice catalog", state.Problem ?? "", StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Ordinary_reads_never_rerun_casting_or_change_the_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-reopen-stability");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        AssignFixedRows(workflow);
        workflow.Randomize(AllAccents);
        string[] casted = WorkflowCastVector(workflow, ["1", "2", "3"]);

        _ = workflow.ReadSnapshot().Cast.Roles;
        _ = workflow.ReadSnapshot().Cast.Readiness;
        foreach (CastRole role in workflow.ReadSnapshot().Cast.Roles)
        {
            _ = workflow.ReadSnapshot().Cast.StateOf(role)?.Assignment;
            _ = workflow.ReadSnapshot().Cast.StateOf(role)?.Problem;
        }
        _ = workflow.ReadSnapshot().Cast.Round;

        Assert.Equal(casted, WorkflowCastVector(workflow, ["1", "2", "3"]));
    }

    [Fact]
    public void Unknown_speaker_spans_arrive_from_the_worker()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-span");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);

        SourceSpan unknown = Assert.Single(workflow.ReadSnapshot().Analysis!.UnknownSpans);
        Assert.Equal(workflow.ReadSnapshot().Import!.IncludedChapters.ElementAt(1).SpineIndex, unknown.SpineIndex);
        Assert.True(unknown.CharStart > 0);
        Assert.True(unknown.CharEnd > unknown.CharStart);
    }

    private static void AssertReady(BookWorkflow workflow)
    {
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete, Describe(workflow));
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
    }

    private static string Describe(BookWorkflow workflow) => string.Join(" | ",
        workflow.ReadSnapshot().Cast.RoleStates.Select(state =>
            $"{state.Role.DisplayName}={(state.Assignment is null ? "none" : $"{state.Assignment.Voice.Provider}/{state.Assignment.Voice.VoiceId}")}:{state.Problem ?? "-"}"));

    private static bool IsFallbackRow(BookWorkflow workflow, CastRole role) =>
        FixedRole(workflow, CastRoleKind.FallbackFemale).RoleKey == role.RoleKey
        || FixedRole(workflow, CastRoleKind.FallbackMale).RoleKey == role.RoleKey;

    private static void AssertNoVoiceAppearsTwice(BookWorkflow workflow)
    {
        VoiceReference[] voices = workflow.ReadSnapshot().Cast.RoleStates
            .Select(state => state.Assignment?.Voice)
            .Where(voice => voice is not null)
            .Select(voice => voice!)
            .ToArray();
        Assert.Equal(voices.Length, voices.Distinct().Count());
    }

    /// <summary>Returns each step's catalog in order and keeps repeating the last one.</summary>
    private sealed class ScriptedCatalog(params ITtsProvider[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            steps[Math.Min(_step++, steps.Length - 1)].Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("Casting tests never synthesize.");
    }
}
