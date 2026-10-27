using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// The weight arithmetic itself: exact proximity costs, gap weights across unknown turns,
/// narration, and chapter boundaries, plus the reproducibility of one pass.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    [Fact]
    public void Proximity_costs_flip_the_choice_on_exact_weights_and_exhausted_pools_collide()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-weight-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // Narrator reserves Aria; the evidence suggestions leave Abel male, Baker female,
        // Charlie unrestricted. US+UK pools minus the reservation: Abel {Ryan}, Baker
        // {Sonia}, Charlie {Ryan, Sonia}. Baker (weight 8) processes before Abel (7), each
        // taking their single-voice pool. Charlie compares cost(Ryan) = w(Abel,Charlie) = 2
        // against cost(Sonia) = w(Baker,Charlie) = 3 → Ryan: the added weighted collision
        // cost decided, not the identity sort (Ryan sorts before Sonia — the identity-trap
        // proof lives in the vector test's Ace row).
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(3, result.FilledCount);
        Assert.Empty(result.Blocked);
        CastRole abel = Role(workflow, "1");
        CastRole baker = Role(workflow, "2");
        CastRole charlie = Role(workflow, "3");
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(abel)?.Assignment);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(baker)?.Assignment);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(charlie)?.Assignment);
        // The eligible collision reads as a readiness conflict naming both holders; Sonia's
        // service unavailability surfaces separately, and the narrator stays manual.
        Assert.Contains(workflow.ReadSnapshot().Cast.Readiness.Problems, problem =>
            problem.Role.RoleKey == abel.RoleKey && problem.Kind == CastProblemKind.Conflict);
        Assert.Contains(workflow.ReadSnapshot().Cast.Readiness.Problems, problem =>
            problem.Role.RoleKey == charlie.RoleKey && problem.Kind == CastProblemKind.Conflict);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
    }

    [Fact]
    public void Gap_weights_unknown_turns_narration_and_chapter_boundaries_flip_visible_assignments()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-scenario-vector");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ScenarioEpub(caseDirectory), "booknlp_output_proximity_scenarios",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // UK-only accents; the narrator reserves Katja and the unknown speaker reserves
        // NoGender, so every character's eligible pool is exactly {Ryan, Sonia} — two
        // voices for fifteen characters, forcing the collision outcomes below. Hand-derived
        // weights (id: name = total): 2 Ace = 6, 11 Kay = 6, the five-weights 1 Abe,
        // 3 Bil, 5 Eve, 10 Jo, 12 Lee, then the four-weight 4 Dan, the three-weights 6 Fay,
        // 8 Hal, 9 Ivo,
        // 13 Ove, 15 Max, and the weight-zero 7 Gia, 14 Nel. Processing order (weight desc,
        // count desc, identity asc) and choices:
        //   Ace→Ryan and Kay→Sonia (no assigned neighbors; Ace by the identity sort,
        //     Kay by least-used), Abe→Sonia (cost Ryan 3 via Ace), Bil→Sonia (cost Ryan 3
        //     via Ace vs Sonia 2 via Abe — a gap swap 3↔2 flips Bil to Ryan), Eve→Ryan
        //     (no assigned neighbors; Sonia leads usage 3-1), Jo→Ryan (cost Sonia 3 via
        //     Kay vs Ryan 0), Lee→Ryan (cost Ryan 2 via Jo vs Sonia 3 via Kay), Dan→Sonia
        //     (cost Ryan 3 via Eve vs Sonia 0), Fay→Sonia (cost Ryan 2 via Eve vs Sonia 1
        //     via Dan — dropping the two-turn gap edge flips Fay to Ryan), Hal→Ryan (no
        //     assigned neighbors; Ryan leads usage 3-6), Ivo→Sonia (cost Ryan 3 via Hal),
        //     Ove→Ryan (no assigned neighbors; Ryan leads usage 3-7), Max→Sonia (cost
        //     Ryan 3 via Ove), then weight-zero Gia→Ryan and Nel→Ryan by least-used —
        //     the exhaustive global vector pins the processing order, the cost
        //     comparisons, the usage and identity tie-breaks, and the forced-collision
        //     readiness conflicts; the dedicated flip books below isolate the
        //     unknown-turn, narration, and boundary behaviors.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], NoGender);

        workflow.AutoCast(UkOnly);

        Assert.Equal(
            [
                "1=en-GB-SoniaNeural", "2=en-GB-RyanNeural", "3=en-GB-SoniaNeural",
                "4=en-GB-SoniaNeural", "5=en-GB-RyanNeural", "6=en-GB-SoniaNeural",
                "7=en-GB-RyanNeural", "8=en-GB-RyanNeural", "9=en-GB-SoniaNeural",
                "10=en-GB-RyanNeural", "11=en-GB-SoniaNeural", "12=en-GB-RyanNeural",
                "13=en-GB-RyanNeural", "14=en-GB-RyanNeural", "15=en-GB-SoniaNeural",
            ],
            WorkflowCastVector(workflow, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15"]));
    }

    [Fact]
    public void Repeating_the_pass_and_fresh_instances_reproduce_the_identical_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-determinism");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ScenarioEpub(caseDirectory), "booknlp_output_proximity_scenarios",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], NoGender);
        workflow.AutoCast(UkOnly);
        string[] first = WorkflowCastVector(workflow, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15"]);

        AutoCastResult repeat = workflow.AutoCast(UkOnly);

        // Repeating the action never reshuffles: identical inputs, identical output.
        Assert.Equal(15, repeat.FilledCount);
        Assert.Empty(repeat.Blocked);
        Assert.Equal(first, WorkflowCastVector(workflow, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15"]));

        BookWorkflow fresh = AnalyzedWorkflow(
            WorkPaths.NewCaseDirectory("autocast-determinism-fresh"),
            ScenarioEpub(caseDirectory, "scenario-again.epub"), "booknlp_output_proximity_scenarios",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        fresh.RefreshCatalog(CancellationToken.None);
        fresh.AssignVoice(fresh.ReadSnapshot().Cast.Roles[0], Katja);
        fresh.AssignVoice(fresh.ReadSnapshot().Cast.Roles[1], NoGender);
        fresh.AutoCast(UkOnly);

        Assert.Equal(first, WorkflowCastVector(fresh, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15"]));
    }

    [Fact]
    public void Unknown_turns_lengthen_the_distance_and_flip_the_visible_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, SingleChapterEpub(caseDirectory, ScenarioChapter3Body, "unknown-gap.epub"),
            "booknlp_output_unknown_gap", new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], NoGender);

        workflow.AutoCast(UkOnly);

        // Hal (weight 3) takes Ryan, Ivo compares cost(Ryan) = 3 and takes Sonia, and
        // weight-zero Gia joins Ryan by least-used. Skipping the unknowns in the turn count
        // gives Gia weight 5 and edges to both, and her cost comparison sends her to Sonia.
        Assert.Equal(
            ["1=en-GB-RyanNeural", "2=en-GB-RyanNeural", "3=en-GB-SoniaNeural"],
            WorkflowCastVector(workflow, ["1", "2", "3"]));
    }

    [Fact]
    public void Narration_occupies_no_turn_and_does_not_reset_proximity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-narration-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, SingleChapterEpub(caseDirectory, ScenarioChapter4Body, "narration.epub"),
            "booknlp_output_narration", new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], NoGender);

        workflow.AutoCast(UkOnly);

        // Kay (weight 6) takes Ryan; Jo's edges to Kay (3) and Lee (2) — narration between
        // them takes no turn and resets nothing — put Jo on Sonia; Lee compares cost(Ryan)
        // = 3 via Jo against cost(Sonia) = 2 via Kay and shares Sonia. A reset or a counted narration turn
        // breaks Kay–Jo, Jo falls to weight zero, and Jo reads Ryan instead.
        Assert.Equal(
            ["1=en-GB-SoniaNeural", "2=en-GB-RyanNeural", "3=en-GB-SoniaNeural"],
            WorkflowCastVector(workflow, ["1", "2", "3"]));
    }

    [Fact]
    public void No_edge_crosses_a_chapter_boundary()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-boundary-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, BoundaryEpub(caseDirectory), "booknlp_output_boundary",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], NoGender);

        workflow.AutoCast(UkOnly);

        // Max and Ove are one turn apart in chapter one (weight 3); Ove and Nel are in
        // different chapters, so Ove–Nel has no edge despite Nel's chapter starting right
        // after Max's last turn. Totals Max 3, Ove 3, Nel 0 → Max Ryan, Ove Sonia, and
        // weight-zero Nel joins Ryan by least-used. A boundary edge (Max→Nel) flips both
        // Nel and Ove to the other voice.
        Assert.Equal(
            ["1=en-GB-RyanNeural", "2=en-GB-RyanNeural", "3=en-GB-SoniaNeural"],
            WorkflowCastVector(workflow, ["1", "2", "3"]));
    }

    [Fact]
    public void Auto_cast_fills_only_unassigned_characters_and_the_manual_minor_character_stays()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-skips");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // The user skips the two most frequent characters (Abel and Baker, ranked first and
        // second) and casts the minor Charlie manually; there is no top-N gate. The pass
        // fills exactly the two skipped characters and never touches the manual choice.
        workflow.AssignVoice(Role(workflow, "3"), Aria);
        Assert.Equal(2, workflow.ReadSnapshot().Cast.PendingAutoCastCount);

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(2, result.FilledCount);
        // Filled rides the processing order: Baker (weight 8) before Abel (7).
        Assert.Equal(
            ["2", "1"],
            result.Filled.Select(role => role.CharacterId!).ToArray());
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
        // The count predicts what the next run would fill or refill: the two automatic
        // characters stay candidates; only Charlie's manual choice is outside the pool.
        Assert.Equal(2, workflow.ReadSnapshot().Cast.PendingAutoCastCount);
    }

    [Fact]
    public void An_empty_eligible_pool_blocks_visibly_with_reason_and_remedies_and_never_reuses_a_reservation()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-empty-pool");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // US-only accents with the narrator on Katja (an unknown-accent voice, reserving
        // nothing from the US pool): Abel (male) has no eligible US voice at all; Baker
        // (female) has exactly Aria; Charlie (unrestricted) is down to Aria alone and must
        // collide with her neighbor Baker — the exhausted pool minimizes, it never
        // guarantees distinct voices.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);

        AutoCastResult result = workflow.AutoCast(UsOnly);

        Assert.Equal(2, result.FilledCount);
        AutoCastBlock abel = Assert.Single(result.Blocked);
        Assert.Equal("1", abel.Role.CharacterId);
        Assert.Contains("No eligible voice for Abel", abel.Reason, StringComparison.Ordinal);
        Assert.Equal(
            ["Broaden the accent filter.", "Change the casting preference.", "Change a manual voice reservation."],
            abel.Remedies.ToArray());
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
        Assert.Contains("Broaden the accent filter.", workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Problem, StringComparison.Ordinal);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
        // The forced collision is visible; the blocked character reads unassigned.
        Assert.Contains(workflow.ReadSnapshot().Cast.Readiness.Problems, problem =>
            problem.Kind == CastProblemKind.Conflict
            && problem.Role.RoleKey is "2" or "3");
        Assert.Contains(workflow.ReadSnapshot().Cast.Readiness.Problems, problem =>
            problem.Role.RoleKey == "1" && problem.Kind == CastProblemKind.Unassigned);
    }

    [Fact]
    public void Unknown_gender_voices_serve_only_unrestricted_characters_when_the_pool_is_exhausted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-gender");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // Other-accents only: Natasha, Katja, and the metadata-unknown NoGender. The
        // narrator reserves Aria and the unknown speaker reserves Ryan — no US/UK voice can
        // appear. Abel (male) finds no eligible voice: metadata-unknown gender never serves
        // a restricted preference. Baker (female) takes Katja; Charlie (unrestricted)
        // compares cost(Katja) = 3 against the unused Natasha (0) and takes Natasha.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Ryan);

        AutoCastResult result = workflow.AutoCast(OtherOnly);

        Assert.Equal(2, result.FilledCount);
        AutoCastBlock abel = Assert.Single(result.Blocked);
        Assert.Equal("1", abel.Role.CharacterId);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);

        // Widening Abel to unrestricted and explicitly recasting: the recast clears every
        // automatic assignment first, so the fresh plan sees only the manual reservations.
        // Baker retakes her cost-0 Katja (identity and her preserved choice agree); Abel,
        // now unrestricted, takes the identity-first cost-0 Natasha (no assigned neighbor
        // holds it — metadata-unknown NoGender and Ryan sort later); Charlie then compares
        // cost(NoGender) = 0 against cost(Natasha) = 2 (via Abel) and cost(Katja) = 3 (via
        // Baker) and takes NoGender, eligible only because the preference is unrestricted.
        workflow.SetCastingPreference("1", CastingPreference.Unrestricted);
        workflow.RecastAutomatic(OtherOnly);

        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Problem);
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(NoGender, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
    }

    [Fact]
    public void A_manual_takeover_relocates_only_the_affected_automatic_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-takeover-relocates");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // UK+other accents; the narrator holds Sonia. Baker (weight 8) takes Katja by the
        // identity sort among her cost-0 unused pool ("de-DE" sorts before "en-AU"); Abel
        // (male) holds the only male UK+other voice Ryan; Charlie (unrestricted) compares
        // cost(Ryan) = 2 against cost(Katja) = 3 and takes the cost-0 unused Natasha. The
        // narrator then takes over the automatic Katja — automatic holdings never reserve —
        // and exactly Baker is repaired: Sonia is free again (the narrator released it), so
        // her cost-0 unused Sonia beats the cost-3 Natasha her neighbor Charlie holds.
        // Charlie's Natasha, Abel's Ryan, and the user's new choice never move.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Sonia);
        workflow.AutoCast(UkAndOther);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);

        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);

        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
    }
}
