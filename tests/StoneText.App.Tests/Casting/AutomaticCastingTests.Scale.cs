using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The scale contract: a 500-character plan is deterministic and complete. The distinct phase
/// costs one pass over the eligible voices per candidate, never one pass per character, so the same
/// inputs reproduce the same plan at 25 and at 317 eligible voices.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    private static readonly CastingPreference[] ScalePreferences =
        [CastingPreference.Male, CastingPreference.Female, CastingPreference.Unrestricted];

    private static readonly AnalysisResult ScaleAnalysis =
        AnalysisResult.FromJson(ScaleAnalysisJson(), "inline");

    [Theory]
    [InlineData(25)]
    [InlineData(317)]
    public void Five_hundred_characters_plan_deterministically_against_25_and_317_eligible_voices(
        int eligibleVoices)
    {
        Assert.Equal(500, ScaleAnalysis.Characters.Count);
        IReadOnlyList<CastRole> candidates = ScaleCandidates(ScaleAnalysis);
        Assert.Equal(500, candidates.Count);
        TtsCatalogResult catalog = ScaleCatalog(eligibleVoices);
        Assert.Equal(eligibleVoices, catalog.Records.Count);
        IReadOnlyDictionary<string, VoiceReference> hints = ScaleHints(catalog);

        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            ScaleAnalysis, candidates, new Dictionary<string, CastAssignment>(), catalog,
            new CastingPass(
                AllAccents,
                new HashSet<VoiceReference>(),
                ExcludedProviders: null,
                7,
                hints,
                new HashSet<VoiceReference>()));
        AutomaticCasting.CastingPlan repeated = AutomaticCasting.Plan(
            ScaleAnalysis, candidates, new Dictionary<string, CastAssignment>(), catalog,
            new CastingPass(
                AllAccents,
                new HashSet<VoiceReference>(),
                ExcludedProviders: null,
                7,
                hints,
                new HashSet<VoiceReference>()));

        Assert.Equal(500, plan.Filled.Count);
        Assert.Empty(plan.Blocked);
        Assert.Equal(PlanVoices(plan), PlanVoices(repeated));
        Assert.Empty(repeated.Blocked);
    }

    /// <summary>
    /// 500 analysis rows with distinct ids, display names, descending passage counts, and pronoun
    /// evidence cycling through male, female, and tied, so the identity ordering and all three
    /// casting preferences are exercised.
    /// </summary>
    private static string ScaleAnalysisJson()
    {
        string[] rows = [.. Enumerable.Range(0, 500).Select(index =>
            $$"""{"character_id":"{{index}}","display_name":"Character {{index:D3}}","passage_count":{{500 - index}},"pronouns":{{ScalePronouns(index)}},"spans":[]}""")];
        return "{\"characters\":[" + string.Join(",", rows) + "]}";
    }

    private static string ScalePronouns(int index) => (index % 3) switch
    {
        0 => $$"""{"he":{{500 - index}}}""",
        1 => $$"""{"she":{{500 - index}}}""",
        _ => """{"he":1,"she":1}""",
    };

    private static IReadOnlyList<CastRole> ScaleCandidates(AnalysisResult analysis) =>
        [.. analysis.Characters.Select(row =>
        {
            int index = int.Parse(row.CharacterId);
            return new CastRole(
                CastRoleKind.Character, row.CharacterId, row.DisplayName, row.PassageCount,
                ScalePreferences[index % ScalePreferences.Length]);
        })];

    /// <summary>Exactly N eligible voices: alternating male and female, US accent, available,
    /// and not multilingual.</summary>
    private static TtsCatalogResult ScaleCatalog(int eligibleVoices) => new(
        [.. Enumerable.Range(0, eligibleVoices).Select(index => CatalogRecord(
            "edge",
            $"en-US-Scale{index:D3}Neural",
            index % 2 == 0 ? VoiceGender.Male : VoiceGender.Female))],
        "fixture-catalog",
        DateTimeOffset.UnixEpoch);

    /// <summary>Two carried hints for real role keys, one per gendered pool.</summary>
    private static Dictionary<string, VoiceReference> ScaleHints(TtsCatalogResult catalog) => new()
    {
        ["0"] = catalog.Records.First(record => record.Gender == VoiceGender.Male).Reference,
        ["1"] = catalog.Records.First(record => record.Gender == VoiceGender.Female).Reference,
    };
}
