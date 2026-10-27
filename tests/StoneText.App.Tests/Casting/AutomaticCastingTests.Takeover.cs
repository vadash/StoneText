using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// Automatic casting against manual decisions: a takeover, a recast over the current pool,
/// and the reads that never rerun casting.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    [Fact]
    public void A_manual_takeover_with_no_alternative_marks_the_holder_visibly_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-takeover-stranded");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // UK-only accents: Abel (male) holds the only male UK voice Ryan; Baker (female)
        // holds Sonia; Charlie (unrestricted) compares cost(Ryan) = 5 vs cost(Sonia) = 3
        // and shares Sonia. The unknown speaker then takes Ryan manually: Abel's eligible
        // pool is empty, so he is visibly unassigned with the remedies — the user's new
        // choice, the narrator, Baker, and Charlie never move.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Katja);
        workflow.AutoCast(UkOnly);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);

        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Ryan);

        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[1])?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
        Assert.Contains("Broaden the accent filter.", workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Problem, StringComparison.Ordinal);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
    }

    [Fact]
    public void Recast_applies_the_current_pool_keeps_manual_choices_and_preserves_previous_choices_among_ties()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-recast");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // First pass under UK+other (Abel unrestricted, Baker female, Charlie
        // unrestricted; the narrator's Aria is reserved outside the pool): Baker (weight 8)
        // takes Katja by the identity sort among her cost-0 unused pool ("de-DE" sorts
        // before "en-AU" and "en-GB"); Abel (7) takes the identity-first Natasha among his
        // cost-0 unused {Ryan, Sonia, Natasha, NoGender} ("en-AU" sorts before "en-GB");
        // Charlie (5) compares cost(Ryan) = 0 against cost(Natasha) = 2 (via Abel) and
        // cost(Katja) = 3 (via Baker) and takes the unused Ryan.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);
        workflow.SetCastingPreference("1", CastingPreference.Unrestricted);
        workflow.AutoCast(UkAndOther);
        Assert.Equal(
            [Natasha, Katja, Ryan],
            AssignmentsOf(workflow, ["1", "2", "3"]));

        // The narrator takes over Natasha. The repair relocates exactly her holder: Abel's
        // pool re-derives without Natasha (now reserved), his neighbors hold Katja and
        // Ryan, and the cost-0 unused Sonia wins the identity sort over NoGender. Baker's
        // Katja and Charlie's Ryan are unaffected and never move.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Natasha);
        Assert.Equal(new CastAssignment(Sonia, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "1"))?.Assignment);
        Assert.Equal(new CastAssignment(Katja, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "2"))?.Assignment);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Automatic), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);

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
        Assert.Equal(new CastAssignment(Natasha, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);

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
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));

        AutoCastResult result = workflow.AutoCast(new AccentSelection(true, true, false));

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(3, result.BlockedCount);
        Assert.All(result.Blocked, block =>
        {
            Assert.Null(workflow.ReadSnapshot().Cast.StateOf(block.Role)?.Assignment);
            Assert.Contains("Refresh the voice catalog.", string.Join(" ", block.Remedies), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Ordinary_reads_never_rerun_casting_or_change_the_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-reopen-stability");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, ProximityEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AutoCast(new AccentSelection(true, true, false));
        string[] casted = WorkflowCastVector(workflow, ["1", "2", "3"]);

        // Reopening and rendering read the workflow; none of these reruns the pass.
        _ = workflow.ReadSnapshot().Cast.Roles;
        _ = workflow.ReadSnapshot().Cast.Readiness;
        foreach (CastRole role in workflow.ReadSnapshot().Cast.Roles)
        {
            _ = workflow.ReadSnapshot().Cast.StateOf(role)?.Assignment;
            _ = workflow.ReadSnapshot().Cast.StateOf(role)?.Problem;
        }
        _ = workflow.ReadSnapshot().Cast.PendingAutoCastCount;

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
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));

        SourceSpan unknown = Assert.Single(workflow.ReadSnapshot().Analysis!.UnknownSpans);
        Assert.Equal(workflow.ReadSnapshot().IncludedChapters[1].SpineIndex, unknown.SpineIndex);
        Assert.True(unknown.CharStart > 0);
        Assert.True(unknown.CharEnd > unknown.CharStart);
    }
}
