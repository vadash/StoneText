using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>The allocation rules themselves: eligible pools, maximum matching, and reuse.</summary>
public sealed partial class AutomaticCastingTests
{
    [Fact]
    public void A_multilingual_voice_is_never_chosen_even_when_it_is_the_only_gender_match()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-multilingual-only");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var catalog = new TtsCatalogResult(
            [CatalogRecord("edge", "en-US-OnlyFemaleMultilingualNeural", VoiceGender.Female, multilingual: true)],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);

        AutomaticCasting.CastingPlan plan = Plan(workflow, [Role(workflow, "2")], catalog);

        Assert.Empty(plan.Filled);
        AutoCastBlock block = Assert.Single(plan.Blocked);
        Assert.Contains("multilingual and banned voices", block.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_static_reserved_banned_or_multilingual_voice_is_never_chosen()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("autocast-never-chosen");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var reserved = new VoiceReference("phonon", "reserved-voice");
        var banned = new VoiceReference("edge", "en-US-BannedNeural");
        var multilingual = new VoiceReference("edge", "en-US-MultilingualNeural");
        var eligible = new VoiceReference("edge", "en-US-EligibleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("phonon", "reserved-voice", VoiceGender.Female),
                CatalogRecord("edge", "en-US-BannedNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-MultilingualNeural", VoiceGender.Female, multilingual: true),
                CatalogRecord("edge", "en-US-EligibleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [Role(workflow, "2")], catalog,
            banned: new HashSet<VoiceReference> { banned },
            reserved: new HashSet<VoiceReference> { reserved });

        Assert.Equal(eligible, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_maximum_matching_does_not_starve_a_later_character_that_needs_a_scarce_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-starving");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var female = new VoiceReference("edge", "en-US-FemaleNeural");
        var male = new VoiceReference("edge", "en-US-MaleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-FemaleNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-MaleNeural", VoiceGender.Male),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var earlier = new CastRole(CastRoleKind.Character, "1", "Earlier", 5, CastingPreference.Unrestricted);
        var later = new CastRole(CastRoleKind.Character, "2", "Later", 1, CastingPreference.Female);
        CastRole[] candidates = [earlier, later];

        // Every round must match the female-only character, even though the earlier unrestricted
        // character could take the same voice. Greedy's pick would depend on the round's hash.
        for (int round = 1; round <= 8; round++)
        {
            AutomaticCasting.CastingPlan plan = Plan(workflow, candidates, catalog, round: round);

            Assert.Equal(2, plan.Filled.Count);
            Assert.Equal(female, plan.Filled.Single(entry => entry.Role.RoleKey == "2").Voice);
            Assert.Equal(male, plan.Filled.Single(entry => entry.Role.RoleKey == "1").Voice);
        }
    }

    [Fact]
    public void A_repeated_voice_starts_only_after_the_unused_voices_are_exhausted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-reuse");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var first = new VoiceReference("edge", "en-US-OnlyFemaleOneNeural");
        var second = new VoiceReference("edge", "en-US-OnlyFemaleTwoNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-OnlyFemaleOneNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-OnlyFemaleTwoNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        CastRole[] candidates =
        [
            new(CastRoleKind.Character, "1", "First", 4, CastingPreference.Female),
            new(CastRoleKind.Character, "2", "Second", 3, CastingPreference.Female),
            new(CastRoleKind.Character, "3", "Third", 2, CastingPreference.Female),
        ];

        AutomaticCasting.CastingPlan plan = Plan(workflow, candidates, catalog, round: 3);

        Assert.Equal(3, plan.Filled.Count);
        VoiceReference[] voices = [.. plan.Filled.Select(entry => entry.Voice)];
        // The first two exhaust the two unused voices; only the third repeats one of them.
        Assert.NotEqual(voices[0], voices[1]);
        Assert.Equal(2, voices.Distinct().Count());
        Assert.Contains(voices[2], new[] { first, second });
    }

    [Fact]
    public void An_unmatched_character_takes_the_least_used_eligible_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("randomize-least-used");
        BookWorkflow workflow = CastingWorkflow(caseDirectory);
        var held = new VoiceReference("edge", "en-US-HeldFemaleNeural");
        var lighter = new VoiceReference("edge", "en-US-LighterFemaleNeural");
        var catalog = new TtsCatalogResult(
            [
                CatalogRecord("edge", "en-US-HeldFemaleNeural", VoiceGender.Female),
                CatalogRecord("edge", "en-US-LighterFemaleNeural", VoiceGender.Female),
            ],
            "fixture-catalog",
            DateTimeOffset.UnixEpoch);
        var role = new CastRole(CastRoleKind.Character, "1", "First", 4, CastingPreference.Female);
        // Two non-candidate holders use the first voice, one uses the second, and both are held by
        // non-candidates, so the character cannot be matched and must reuse the least-used one.
        var assignments = new Dictionary<string, CastAssignment>
        {
            ["narrator"] = new(held, VoiceProvenance.Manual),
            ["previous"] = new(lighter, VoiceProvenance.Manual),
            ["older"] = new(held, VoiceProvenance.Manual),
        };

        AutomaticCasting.CastingPlan plan = Plan(
            workflow, [role], catalog, round: 3, assignments: assignments);

        Assert.Equal(lighter, Assert.Single(plan.Filled).Voice);
    }

}
