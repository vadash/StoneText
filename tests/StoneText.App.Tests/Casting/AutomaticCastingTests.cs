using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Automatic casting at the public BookWorkflow seam over the real fixture workers: the
/// deterministic proximity-weighted pass that fills only the characters without a manual
/// voice assignment. Every weight-sensitive assertion is a resulting-cast outcome whose
/// comment carries the hand-computed weights; readiness names the exhausted-pool collisions.
/// The scenario book (booknlp_output_proximity_scenarios) engineers five independent
/// chapters — three-turn and two-turn gaps, three-turn-across-unknown lengthening, narration
/// between adjacent turns, and a cross-chapter pair — so a weight or turn-counting bug flips
/// a visible assignment. Automatic choices never synthesize, never start a conversion, and
/// never reserve against a later manual decision.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class AutomaticCastingTests
{
    // The writer-fixture book (booknlp_output_proximity): Abel (he/his → male), Baker
    // (she/her → female), Charlie (absent evidence → unrestricted). Chapter 1 dialogue turns:
    // Abel Baker Charlie; chapter 2: Abel Unknown Baker.
    //   weight(Abel,Baker)   = 3 (ch1, one turn) + 2 (ch2, unknown between) = 5
    //   weight(Abel,Charlie) = 2 (ch1, two turns)                           = 2
    //   weight(Baker,Charlie)= 3 (ch1, one turn)                            = 3
    // Totals: Baker 8, Abel 7, Charlie 5; counts 2/2/1; order Baker, Abel, Charlie.
    private const string ProximityChapter1Body =
        "Abel said, \"Alpha one.\" Baker said, \"Bravo two.\" \"Charlie three,\" said Charlie.";
    private const string ProximityChapter2Body =
        "Abel spoke, \"Delta one.\" The wind muttered, \"Unknown words.\" Baker replied, \"Echo two.\"";

    // The scenario book (booknlp_output_proximity_scenarios): fifteen single-passage
    // characters across six independent chapters — three-turn and two-turn gaps,
    // three-turn-across-unknown lengthening, narration between adjacent turns, and a
    // cross-chapter pair — so a weight or turn-counting bug flips a visible assignment.
    // With only two eligible UK voices the whole pass is one deterministic vector: the
    // processing order (weight desc, count desc, identity asc), the collision-cost choice
    // (Abe, Bil, Jo, Lee, and Max take the side their assigned neighbors' edges make
    // cheaper), the identity tie-break (Ace lands on Ryan only because it sorts before
    // Sonia at zero cost and equal usage), the least-used tie-breaks (Kay, Eve, Hal, Ove,
    // and the weight-zero Gia and Nel take the lighter side of the pool), and the forced
    // collisions' readiness conflicts. The dedicated flip books below pin the
    // unknown-turn, narration, and boundary behaviors that a global run cannot isolate.
    private const string ScenarioChapter1Body = "Abe said, \"One.\" Ace said, \"Two.\" Bil said, \"Three.\"";
    private const string ScenarioChapter2Body = "Dan said, \"One.\" Eve said, \"Two.\" \"Hey.\" Fay said, \"Four.\"";
    private const string ScenarioChapter3Body =
        "Gia said, \"One.\" \"Two.\" \"Three.\" \"Four.\" Hal said, \"Five.\" Ivo said, \"Six.\"";
    private const string ScenarioChapter4Body =
        "Jo said, \"One.\" The wind hummed. Kay said, \"Two.\" The wind hummed. \"Three.\" said Lee.";
    private const string ScenarioChapter5Body = "Ove said, \"Zero.\" Max said, \"One.\"";
    private const string ScenarioChapter6Body = "\"Unknown.\" \"Unknown.\" Nel said, \"Three.\"";

    // The dedicated flip books isolate one turn-counting behavior each, so the hand-derived
    // vector is a two-voice independent pass whose every assignment is weight-exact:
    //   unknown_gap: Gia —unknown—unknown—unknown— Hal —1— Ivo. The three unknowns push Gia
    //     four turns from Hal, so only w(Hal,Ivo)=3 exists (totals Hal 3, Ivo 3, Gia 0):
    //     Hal takes Ryan, Ivo takes Sonia, and weight-zero Gia lands on Ryan by least-used.
    //     Skipping unknowns in the turn count adds w(Gia,Hal)=3 and w(Gia,Ivo)=2, Gia
    //     processes at weight 5, and her cost comparison sends her to Sonia.
    //   narration: Jo —narration— Kay —narration— Lee. Narration occupies no turn and does
    //     not reset proximity: w(Jo,Kay)=3, w(Kay,Lee)=3, w(Jo,Lee)=2 (totals Jo 5, Kay 6,
    //     Lee 5) → Kay Ryan, Jo Sonia (cost 3), Lee Sonia (cost 2 < 3). Counting narration
    //     as a turn or resetting at it breaks the Kay–Jo edge, Jo falls to weight zero, and
    //     Jo lands on Ryan instead.
    //   boundary: ch1 "Ove Max" (w(Ove,Max)=3, Max last turn), ch2 "Unknown Unknown Nel".
    //     No edge crosses the boundary: totals Max 3, Ove 3, Nel 0 → Max Ryan, Ove Sonia,
    //     Nel Ryan (least-used). A boundary edge adds w(Max,Nel)=3 and both Nel and Ove
    //     flip sides of the pool.

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Natasha = new("edge", "en-AU-NatashaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference Sonia = new("edge", "en-GB-SoniaNeural");

    private static readonly AccentSelection UkOnly = new(false, true, false);
    private static readonly AccentSelection UsOnly = new(true, false, false);
    private static readonly AccentSelection OtherOnly = new(false, false, true);
    private static readonly AccentSelection UkAndOther = new(false, true, true);
    private static readonly AccentSelection AllAccents = new(true, true, true);

    [Fact]
    public void Proximity_costs_flip_the_choice_on_exact_weights_and_exhausted_pools_collide()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-weight-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // Narrator reserves Aria; the evidence suggestions leave Abel male, Baker female,
        // Charlie unrestricted. US+UK pools minus the reservation: Abel {Ryan}, Baker
        // {Sonia}, Charlie {Ryan, Sonia}. Baker (weight 8) processes before Abel (7), each
        // taking their single-voice pool. Charlie compares cost(Ryan) = w(Abel,Charlie) = 2
        // against cost(Sonia) = w(Baker,Charlie) = 3 → Ryan: the added weighted collision
        // cost decided, not the identity sort (Ryan sorts before Sonia — the identity-trap
        // proof lives in the vector test's Ace row).
        workflow.AssignVoice(workflow.CastRoles[0], Aria);

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(3, result.FilledCount);
        Assert.Empty(result.Blocked);
        CastRole abel = Role(workflow, "1");
        CastRole baker = Role(workflow, "2");
        CastRole charlie = Role(workflow, "3");
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.Assignment(abel));
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.Assignment(baker));
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.Assignment(charlie));
        // The eligible collision reads as a readiness conflict naming both holders; Sonia's
        // service unavailability surfaces separately, and the narrator stays manual.
        Assert.Contains(workflow.Readiness.Problems, problem =>
            problem.Role.RoleKey == abel.RoleKey && problem.Kind == CastProblemKind.Conflict);
        Assert.Contains(workflow.Readiness.Problems, problem =>
            problem.Role.RoleKey == charlie.RoleKey && problem.Kind == CastProblemKind.Conflict);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.Assignment(workflow.CastRoles[0]));
    }

    [Fact]
    public void Gap_weights_unknown_turns_narration_and_chapter_boundaries_flip_visible_assignments()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-scenario-vector");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ScenarioEpub(caseDirectory), "booknlp_output_proximity_scenarios",
            new EdgeProvider(FixtureOptions("catalog-ok")));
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
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AssignVoice(workflow.CastRoles[1], NoGender);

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
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AssignVoice(workflow.CastRoles[1], NoGender);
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
            new EdgeProvider(FixtureOptions("catalog-ok")));
        fresh.RefreshCatalog(CancellationToken.None);
        fresh.AssignVoice(fresh.CastRoles[0], Katja);
        fresh.AssignVoice(fresh.CastRoles[1], NoGender);
        fresh.AutoCast(UkOnly);

        Assert.Equal(first, WorkflowCastVector(fresh, ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15"]));
    }

    [Fact]
    public void Unknown_turns_lengthen_the_distance_and_flip_the_visible_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-flip");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, SingleChapterEpub(caseDirectory, ScenarioChapter3Body, "unknown-gap.epub"),
            "booknlp_output_unknown_gap", new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AssignVoice(workflow.CastRoles[1], NoGender);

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
            "booknlp_output_narration", new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AssignVoice(workflow.CastRoles[1], NoGender);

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
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AssignVoice(workflow.CastRoles[1], NoGender);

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
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // The user skips the two most frequent characters (Abel and Baker, ranked first and
        // second) and casts the minor Charlie manually; there is no top-N gate. The pass
        // fills exactly the two skipped characters and never touches the manual choice.
        workflow.AssignVoice(Role(workflow, "3"), Aria);
        Assert.Equal(2, workflow.PendingAutoCastCount);

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(2, result.FilledCount);
        // Filled rides the processing order: Baker (weight 8) before Abel (7).
        Assert.Equal(
            ["2", "1"],
            result.Filled.Select(role => role.CharacterId!).ToArray());
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.Assignment(Role(workflow, "3")));
        // The count predicts what the next run would fill or refill: the two automatic
        // characters stay candidates; only Charlie's manual choice is outside the pool.
        Assert.Equal(2, workflow.PendingAutoCastCount);
    }

    [Fact]
    public void An_empty_eligible_pool_blocks_visibly_with_reason_and_remedies_and_never_reuses_a_reservation()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-empty-pool");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // US-only accents with the narrator on Katja (an unknown-accent voice, reserving
        // nothing from the US pool): Abel (male) has no eligible US voice at all; Baker
        // (female) has exactly Aria; Charlie (unrestricted) is down to Aria alone and must
        // collide with her neighbor Baker — the exhausted pool minimizes, it never
        // guarantees distinct voices.
        workflow.AssignVoice(workflow.CastRoles[0], Katja);

        AutoCastResult result = workflow.AutoCast(UsOnly);

        Assert.Equal(2, result.FilledCount);
        AutoCastBlock abel = Assert.Single(result.Blocked);
        Assert.Equal("1", abel.Role.CharacterId);
        Assert.Contains("No eligible voice for Abel", abel.Reason, StringComparison.Ordinal);
        Assert.Equal(
            ["Broaden the accent filter.", "Change the casting preference.", "Change a manual voice reservation."],
            abel.Remedies.ToArray());
        Assert.Null(workflow.Assignment(Role(workflow, "1")));
        Assert.Contains("Broaden the accent filter.", workflow.CastingNote(Role(workflow, "1")), StringComparison.Ordinal);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));
        // The forced collision is visible; the blocked character reads unassigned.
        Assert.Contains(workflow.Readiness.Problems, problem =>
            problem.Kind == CastProblemKind.Conflict
            && problem.Role.RoleKey is "2" or "3");
        Assert.Contains(workflow.Readiness.Problems, problem =>
            problem.Role.RoleKey == "1" && problem.Kind == CastProblemKind.Unassigned);
    }

    [Fact]
    public void Unknown_gender_voices_serve_only_unrestricted_characters_when_the_pool_is_exhausted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-gender");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // Other-accents only: Natasha, Katja, and the metadata-unknown NoGender. The
        // narrator reserves Aria and the unknown speaker reserves Ryan — no US/UK voice can
        // appear. Abel (male) finds no eligible voice: metadata-unknown gender never serves
        // a restricted preference. Baker (female) takes Katja; Charlie (unrestricted)
        // compares cost(Katja) = 3 against the unused Natasha (0) and takes Natasha.
        workflow.AssignVoice(workflow.CastRoles[0], Aria);
        workflow.AssignVoice(workflow.CastRoles[1], Ryan);

        AutoCastResult result = workflow.AutoCast(OtherOnly);

        Assert.Equal(2, result.FilledCount);
        AutoCastBlock abel = Assert.Single(result.Blocked);
        Assert.Equal("1", abel.Role.CharacterId);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));

        // Widening Abel to unrestricted and explicitly recasting: the recast clears every
        // automatic assignment first, so the fresh plan sees only the manual reservations.
        // Baker retakes her cost-0 Katja (identity and her preserved choice agree); Abel,
        // now unrestricted, takes the identity-first cost-0 Natasha (no assigned neighbor
        // holds it — metadata-unknown NoGender and Ryan sort later); Charlie then compares
        // cost(NoGender) = 0 against cost(Natasha) = 2 (via Abel) and cost(Katja) = 3 (via
        // Baker) and takes NoGender, eligible only because the preference is unrestricted.
        workflow.SetCastingPreference("1", CastingPreference.Unrestricted);
        workflow.RecastAutomatic(OtherOnly);

        Assert.Null(workflow.CastingNote(Role(workflow, "1")));
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "1")));
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(NoGender, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));
    }

    [Fact]
    public void A_manual_takeover_relocates_only_the_affected_automatic_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-takeover-relocates");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // UK+other accents; the narrator holds Sonia. Baker (weight 8) takes Katja by the
        // identity sort among her cost-0 unused pool ("de-DE" sorts before "en-AU"); Abel
        // (male) holds the only male UK+other voice Ryan; Charlie (unrestricted) compares
        // cost(Ryan) = 2 against cost(Katja) = 3 and takes the cost-0 unused Natasha. The
        // narrator then takes over the automatic Katja — automatic holdings never reserve —
        // and exactly Baker is repaired: Sonia is free again (the narrator released it), so
        // her cost-0 unused Sonia beats the cost-3 Natasha her neighbor Charlie holds.
        // Charlie's Natasha, Abel's Ryan, and the user's new choice never move.
        workflow.AssignVoice(workflow.CastRoles[0], Sonia);
        workflow.AutoCast(UkAndOther);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));

        workflow.AssignVoice(workflow.CastRoles[0], Katja);

        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual), workflow.Assignment(workflow.CastRoles[0]));
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "1")));
    }

    [Fact]
    public void A_manual_takeover_with_no_alternative_marks_the_holder_visibly_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-takeover-stranded");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // UK-only accents: Abel (male) holds the only male UK voice Ryan; Baker (female)
        // holds Sonia; Charlie (unrestricted) compares cost(Ryan) = 5 vs cost(Sonia) = 3
        // and shares Sonia. The unknown speaker then takes Ryan manually: Abel's eligible
        // pool is empty, so he is visibly unassigned with the remedies — the user's new
        // choice, the narrator, Baker, and Charlie never move.
        workflow.AssignVoice(workflow.CastRoles[0], Katja);
        workflow.AutoCast(UkOnly);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "1")));

        workflow.AssignVoice(workflow.CastRoles[1], Ryan);

        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Manual), workflow.Assignment(workflow.CastRoles[1]));
        Assert.Null(workflow.Assignment(Role(workflow, "1")));
        Assert.Contains("Broaden the accent filter.", workflow.CastingNote(Role(workflow, "1")), StringComparison.Ordinal);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual), workflow.Assignment(workflow.CastRoles[0]));
    }

    [Fact]
    public void Recast_applies_the_current_pool_keeps_manual_choices_and_preserves_previous_choices_among_ties()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-recast");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        // First pass under UK+other (Abel unrestricted, Baker female, Charlie
        // unrestricted; the narrator's Aria is reserved outside the pool): Baker (weight 8)
        // takes Katja by the identity sort among her cost-0 unused pool ("de-DE" sorts
        // before "en-AU" and "en-GB"); Abel (7) takes the identity-first Natasha among his
        // cost-0 unused {Ryan, Sonia, Natasha, NoGender} ("en-AU" sorts before "en-GB");
        // Charlie (5) compares cost(Ryan) = 0 against cost(Natasha) = 2 (via Abel) and
        // cost(Katja) = 3 (via Baker) and takes the unused Ryan.
        workflow.AssignVoice(workflow.CastRoles[0], Aria);
        workflow.SetCastingPreference("1", CastingPreference.Unrestricted);
        workflow.AutoCast(UkAndOther);
        Assert.Equal(
            [Natasha, Katja, Ryan],
            AssignmentsOf(workflow, ["1", "2", "3"]));

        // The narrator takes over Natasha. The repair relocates exactly her holder: Abel's
        // pool re-derives without Natasha (now reserved), his neighbors hold Katja and
        // Ryan, and the cost-0 unused Sonia wins the identity sort over NoGender. Baker's
        // Katja and Charlie's Ryan are unaffected and never move.
        workflow.AssignVoice(workflow.CastRoles[0], Natasha);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "1")));
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "2")));
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.Assignment(Role(workflow, "3")));

        AutoCastResult recast = workflow.RecastAutomatic(UkAndOther);

        // Recast keeps every manual choice fixed; the pools re-derive (Natasha is now
        // reserved) and the previous automatic choices seed the preservation step: Baker
        // retakes her cost-0 Katja (her pool leaves {Sonia, Katja}), Abel keeps his
        // cost-0 Sonia (his preserved choice; the equally cost-0 NoGender loses), and
        // Charlie keeps his cost-0 Ryan (again over the equally cost-0 NoGender) —
        // automatic choices never reshuffle among equally good candidates.
        Assert.Equal(3, recast.FilledCount);
        Assert.Equal(
            [Sonia, Katja, Ryan],
            AssignmentsOf(workflow, ["1", "2", "3"]));
        Assert.All(AssignmentsOfRecords(workflow, ["1", "2", "3"]),
            assignment => Assert.Equal(VoiceProvenance.Automatic, assignment.Provenance));
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Manual), workflow.Assignment(workflow.CastRoles[0]));

        // Repeating the recast reproduces the identical cast.
        workflow.RecastAutomatic(UkAndOther);
        Assert.Equal(
            [Sonia, Katja, Ryan],
            AssignmentsOf(workflow, ["1", "2", "3"]));
    }

    [Fact]
    public void Without_a_catalog_every_candidate_blocks_with_a_refresh_remedy()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-no-catalog");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(3, result.BlockedCount);
        Assert.All(result.Blocked, block =>
        {
            Assert.Null(workflow.Assignment(block.Role));
            Assert.Contains("Refresh the voice catalog.", string.Join(" ", block.Remedies), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Ordinary_reads_never_rerun_casting_or_change_the_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-reopen-stability");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AutoCast(new AccentSelection(true, true, false));
        string[] casted = WorkflowCastVector(workflow, ["1", "2", "3"]);

        // Reopening and rendering read the workflow; none of these reruns the pass.
        _ = workflow.CastRoles;
        _ = workflow.Readiness;
        foreach (CastRole role in workflow.CastRoles)
        {
            _ = workflow.Assignment(role);
            _ = workflow.CastingNote(role);
        }
        _ = workflow.PendingAutoCastCount;

        Assert.Equal(casted, WorkflowCastVector(workflow, ["1", "2", "3"]));
        Assert.All(AssignmentsOfRecords(workflow, ["1", "2", "3"]),
            assignment => Assert.Equal(VoiceProvenance.Automatic, assignment.Provenance));
    }

    [Fact]
    public void Unknown_speaker_spans_arrive_from_the_worker_and_occupy_proximity_turns()
    {
        // The canned worker runs the production normalizer, so the unattributed "Unknown
        // words." passage of the writer-fixture chapter 2 must arrive as an unknown span —
        // and the flip test above proves it occupies a turn (without it, weight(Abel,Baker)
        // would be 6 and the choice vector collapses onto different voices).
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-unknown-span");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new EdgeProvider(FixtureOptions("catalog-ok")));

        SourceSpan unknown = Assert.Single(workflow.CurrentAnalysis!.UnknownSpans);
        Assert.Equal(workflow.GetIncludedChapters()[1].SpineIndex, unknown.SpineIndex);
        Assert.True(unknown.CharStart > 0);
        Assert.True(unknown.CharEnd > unknown.CharStart);
    }

    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    private static string ProximityEpub(string caseDirectory, string fileName = "proximity.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ProximityChapter1Body)
            .AddChapter("Text/ch02.xhtml", ProximityChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string ScenarioEpub(string caseDirectory, string fileName = "scenarios.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ScenarioChapter1Body)
            .AddChapter("Text/ch02.xhtml", ScenarioChapter2Body)
            .AddChapter("Text/ch03.xhtml", ScenarioChapter3Body)
            .AddChapter("Text/ch04.xhtml", ScenarioChapter4Body)
            .AddChapter("Text/ch05.xhtml", ScenarioChapter5Body)
            .AddChapter("Text/ch06.xhtml", ScenarioChapter6Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml",
                "Text/ch04.xhtml", "Text/ch05.xhtml", "Text/ch06.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string SingleChapterEpub(string caseDirectory, string body, string fileName)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", body)
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string BoundaryEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ScenarioChapter5Body)
            .AddChapter("Text/ch02.xhtml", ScenarioChapter6Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "boundary.epub");
    }

    private static BookWorkflow AnalyzedWorkflow(
        string caseDirectory, string epubPath, string fixtureDirectory, IEdgeSpeechProvider? edge = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444",
            (job, cancellation, progress) => FixtureAnalyze(job, progress, fixtureDirectory, cancellation), edge);
        workflow.Import(epubPath);
        workflow.Analyze();
        return workflow;
    }

    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, IProgress<WorkerProtocol.AnalysisProgress>? progress,
        string fixtureDirectory, CancellationToken cancellation)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = job.WorkRoot,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", fixtureDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = job.WorkRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static CastRole Role(BookWorkflow workflow, string characterId) =>
        workflow.CastRoles.Single(role => role.CharacterId == characterId);

    private static string[] WorkflowCastVector(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.Assignment(Role(workflow, id)) is { } assignment
                ? (id, (VoiceReference?)assignment.Voice)
                : (id, null))
            .Select(entry => $"{entry.id}={entry.Item2?.VoiceId ?? "unassigned"}")
            .ToArray();

    private static VoiceReference[] AssignmentsOf(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.Assignment(Role(workflow, id))!.Voice).ToArray();

    private static CastAssignment[] AssignmentsOfRecords(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.Assignment(Role(workflow, id))!).ToArray();
}
