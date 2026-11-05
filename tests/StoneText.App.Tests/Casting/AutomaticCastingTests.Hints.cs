using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Carried hints in the allocation: a hint ranks first for its candidate, and the candidate never
/// evicts the holder of its own hint, so a hint a higher-priority character already holds leaves
/// the carried candidate on its next ranked voice. Every other voice stays displaceable by an
/// augmenting path, so a later character whose pool is the hint still gets it and the carried
/// candidate moves to another distinct voice. A carried candidate reuses the hint once every
/// distinct voice is taken, and an ineligible hint falls back to the ordinary rules.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    [Fact]
    public void A_free_carried_hint_is_taken_by_its_candidate()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-free");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("edge", "en-US-HintFemaleNeural");
        var other = new VoiceReference("edge", "en-US-OtherFemaleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-HintFemaleNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-OtherFemaleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var carried = new CastRole(CastRoleKind.Character, "1", "Carried", 4, CastingPreference.Female);

        // Round 1 ranks the other voice first, so only the hint rule can pick the hint.
        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [carried], catalog, round: 1,
            hints: new Dictionary<string, VoiceReference> { ["1"] = hint });

        Assert.Equal(hint, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_higher_priority_character_takes_a_free_hint_and_the_carried_candidate_takes_a_distinct_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-taken");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("edge", "en-US-OnlyMaleHintNeural");
        var other = new VoiceReference("edge", "en-US-OnlyFemaleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-OnlyMaleHintNeural", VoiceGender.Male),
                CatalogRecord("edge", "en-US-OnlyFemaleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        // The newcomer's pool is exactly the hint, so it must take the hint first.
        var newcomer = new CastRole(CastRoleKind.Character, "1", "Newcomer", 10, CastingPreference.Male);
        var carried = new CastRole(CastRoleKind.Character, "2", "Carried", 1, CastingPreference.Unrestricted);

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [newcomer, carried], catalog, round: 1,
            hints: new Dictionary<string, VoiceReference> { ["2"] = hint });

        Assert.Equal(hint, plan.Filled.Single(entry => entry.Role.RoleKey == "1").Voice);
        Assert.Equal(other, plan.Filled.Single(entry => entry.Role.RoleKey == "2").Voice);
    }

    [Fact]
    public void A_carried_candidate_reuses_its_hint_when_every_distinct_voice_is_held()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-reuse");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("edge", "en-US-HeavierHintNeural");
        var lighter = new VoiceReference("edge", "en-US-LighterNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-HeavierHintNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-LighterNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var carried = new CastRole(CastRoleKind.Character, "1", "Carried", 4, CastingPreference.Female);
        // Non-candidates hold both voices, and the hint has the higher usage count, so the
        // least-used rule alone would choose the other voice.
        var assignments = new Dictionary<string, CastAssignment>
        {
            ["narrator"] = new(hint, VoiceProvenance.Manual),
            ["previous"] = new(lighter, VoiceProvenance.Manual),
            ["older"] = new(hint, VoiceProvenance.Manual),
        };

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [carried], catalog, round: 1, assignments: assignments,
            hints: new Dictionary<string, VoiceReference> { ["1"] = hint });

        Assert.Equal(hint, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_later_character_that_needs_the_hint_is_still_matched_distinctly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-needed-distinct");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("edge", "en-US-NeededMaleNeural");
        var other = new VoiceReference("edge", "en-US-SpareFemaleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-NeededMaleNeural", VoiceGender.Male),
                CatalogRecord("edge", "en-US-SpareFemaleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var carried = new CastRole(CastRoleKind.Character, "1", "Carried", 4, CastingPreference.Unrestricted);
        // The later character's pool is exactly the hint, so the matching stays maximum only when an
        // augmenting path moves the carried candidate to the other distinct voice.
        var later = new CastRole(CastRoleKind.Character, "2", "Later", 1, CastingPreference.Male);

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [carried, later], catalog, round: 1,
            hints: new Dictionary<string, VoiceReference> { ["1"] = hint });

        Assert.Equal(hint, plan.Filled.Single(entry => entry.Role.RoleKey == "2").Voice);
        Assert.Equal(other, plan.Filled.Single(entry => entry.Role.RoleKey == "1").Voice);
    }

    [Fact]
    public void A_banned_hint_falls_back_to_the_ordinary_rules()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-banned");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("edge", "en-US-BannedHintNeural");
        var other = new VoiceReference("edge", "en-US-EligibleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-BannedHintNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-EligibleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var carried = new CastRole(CastRoleKind.Character, "1", "Carried", 4, CastingPreference.Female);

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [carried], catalog, round: 1,
            banned: new HashSet<VoiceReference> { hint },
            hints: new Dictionary<string, VoiceReference> { ["1"] = hint });

        Assert.Equal(other, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_reserved_hint_falls_back_to_the_ordinary_rules()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-hint-reserved");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var hint = new VoiceReference("phonon", "reserved-hint");
        var other = new VoiceReference("edge", "en-US-EligibleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("phonon", "reserved-hint", VoiceGender.Female),
                CatalogRecord("edge", "en-US-EligibleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var carried = new CastRole(CastRoleKind.Character, "1", "Carried", 4, CastingPreference.Female);

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [carried], catalog, round: 1,
            reserved: new HashSet<VoiceReference> { hint },
            hints: new Dictionary<string, VoiceReference> { ["1"] = hint });

        Assert.Equal(other, Assert.Single(plan.Filled).Voice);
    }
}
