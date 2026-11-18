using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The planner's published voice offer: the per-preference eligible pools the picker marks
/// from, built by the same filter a plan reads. Each pool below equals the voices a plan over
/// the same inputs could place, sampled across accents, preferences, bans, reservations, and
/// the multilingual exclusion.
/// </summary>
public sealed class VoiceOfferTests
{
    private static readonly VoiceReference FemaleUs = new("edge", "en-US-FemaleNeural");
    private static readonly VoiceReference MaleUs = new("edge", "en-US-MaleNeural");
    private static readonly VoiceReference FemaleUk = new("edge", "en-GB-FemaleNeural");
    private static readonly VoiceReference UnknownUs = new("edge", "en-US-UnknownNeural");
    private static readonly VoiceReference MultiUs = new("edge", "en-US-AvaMultilingualNeural");
    private static readonly VoiceReference ReservedVoice = new("phonon", "reserved-voice");

    private static readonly AccentSelection UsOnly = new(true, false, false);
    private static readonly AccentSelection UkOnly = new(false, true, false);
    private static readonly AccentSelection OtherOnly = new(false, false, true);
    private static readonly AccentSelection AllAccents = new(true, true, true);

    private static readonly AnalysisResult TwoCharacters = AnalysisResult.FromJson(
        """
        {"characters":[
          {"character_id":"1","display_name":"Tom","passage_count":2,"pronouns":{"he":2},"spans":[]},
          {"character_id":"2","display_name":"Anna","passage_count":1,"pronouns":{"she":2},"spans":[]}
        ]}
        """,
        "inline");

    private static TtsCatalogResult Catalog() => new(
        [
            Record(FemaleUs, VoiceGender.Female, VoiceAccent.Us),
            Record(MaleUs, VoiceGender.Male, VoiceAccent.Us),
            Record(FemaleUk, VoiceGender.Female, VoiceAccent.Uk),
            Record(UnknownUs, VoiceGender.Unknown, VoiceAccent.Unknown),
            Record(MultiUs, VoiceGender.Female, VoiceAccent.Us, multilingual: true),
            Record(ReservedVoice, VoiceGender.Female, VoiceAccent.Us),
        ],
        "fixture-catalog",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(
        VoiceReference voice,
        VoiceGender gender,
        VoiceAccent accent,
        bool multilingual = false) => new(
            voice,
            BuiltIn: true,
            voice.VoiceId,
            Description: null,
            gender,
            accent,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null,
            Multilingual: multilingual);

    private static CastRole Character(string id, string name, int passages, CastingPreference? preference) =>
        new(CastRoleKind.Character, id, name, passages, preference);

    private static HashSet<VoiceReference> NoVoices() => [];

    private static CastingPass Pass(
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        int round = 0) => new(
            accents,
            banned,
            ExcludedProviders: null,
            round,
            new Dictionary<string, VoiceReference>(),
            reserved);

    private static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Offer(
        TtsCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved) =>
        AutomaticCasting.Offer(catalog, Pass(accents, banned, reserved));

    private static HashSet<VoiceReference> Pool(
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> offer,
        CastingPreference preference) => [.. offer[preference]];

    private static AutomaticCasting.CastingPlan PlanFor(
        TtsCatalogResult catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        CastingPreference preference) => AutomaticCasting.Plan(
            TwoCharacters,
            [Character("probe", "Probe", 1, preference)],
            new Dictionary<string, CastAssignment>(),
            catalog,
            Pass(accents, banned, reserved, round: 1));

    private static void AssertOfferEqualsPlanPools(
        TtsCatalogResult catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved)
    {
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> offer =
            Offer(catalog, accents, banned, reserved);
        foreach (CastingPreference preference in OfferPreferences)
        {
            HashSet<VoiceReference> pool = Pool(offer, preference);
            AutomaticCasting.CastingPlan plan = PlanFor(catalog, accents, banned, reserved, preference);
            if (plan.Blocked.Count == 1)
            {
                Assert.Empty(pool);
                continue;
            }
            VoiceReference placed = Assert.Single(plan.Filled).Voice;
            Assert.Contains(placed, pool);
            foreach (VoiceReference voice in pool)
                Assert.DoesNotContain(voice, plan.Blocked.Select(block => block.Voice));
        }
    }

    private static readonly CastingPreference[] OfferPreferences =
    [
        CastingPreference.Unrestricted,
        CastingPreference.Male,
        CastingPreference.Female,
    ];

    [Fact]
    public void The_accent_selection_narrows_each_pool()
    {
        TtsCatalogResult catalog = Catalog();
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> us =
            Offer(catalog, UsOnly, NoVoices(), NoVoices());

        Assert.DoesNotContain(FemaleUk, us[CastingPreference.Female]);
        Assert.Contains(FemaleUs, us[CastingPreference.Female]);
        Assert.Contains(
            FemaleUk,
            Offer(catalog, UkOnly, NoVoices(), NoVoices())[CastingPreference.Female]);
        Assert.DoesNotContain(FemaleUs, Offer(catalog, UkOnly, NoVoices(), NoVoices())[CastingPreference.Female]);
    }

    [Fact]
    public void The_offer_pools_equal_the_plan_pools_across_accents_bans_and_reservations()
    {
        TtsCatalogResult catalog = Catalog();
        AssertOfferEqualsPlanPools(catalog, AllAccents, NoVoices(), NoVoices());
        AssertOfferEqualsPlanPools(catalog, UsOnly, NoVoices(), NoVoices());
        AssertOfferEqualsPlanPools(catalog, UkOnly, NoVoices(), NoVoices());
        AssertOfferEqualsPlanPools(catalog, AllAccents, new HashSet<VoiceReference> { FemaleUs }, NoVoices());
        AssertOfferEqualsPlanPools(
            catalog,
            AllAccents,
            NoVoices(),
            new HashSet<VoiceReference> { ReservedVoice });
        AssertOfferEqualsPlanPools(
            catalog,
            UsOnly,
            new HashSet<VoiceReference> { FemaleUs, MaleUs },
            new HashSet<VoiceReference> { ReservedVoice });
    }

    [Fact]
    public void A_banned_reserved_or_multilingual_voice_leaves_every_pool()
    {
        TtsCatalogResult catalog = Catalog();
        var banned = new HashSet<VoiceReference> { FemaleUs };
        var reserved = new HashSet<VoiceReference> { ReservedVoice };
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> offer =
            Offer(catalog, AllAccents, banned, reserved);

        foreach (IReadOnlyList<VoiceReference> pool in offer.Values)
        {
            Assert.DoesNotContain(FemaleUs, pool);
            Assert.DoesNotContain(ReservedVoice, pool);
            Assert.DoesNotContain(MultiUs, pool);
        }
    }

    [Fact]
    public void An_unknown_gender_voice_serves_only_the_unrestricted_pool()
    {
        TtsCatalogResult catalog = Catalog();
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> offer =
            Offer(catalog, AllAccents, NoVoices(), NoVoices());
        Assert.Contains(UnknownUs, offer[CastingPreference.Unrestricted]);
        Assert.DoesNotContain(UnknownUs, offer[CastingPreference.Male]);
        Assert.DoesNotContain(UnknownUs, offer[CastingPreference.Female]);
    }

    [Fact]
    public void A_null_catalog_offers_nothing()
    {
        Assert.Empty(Offer(null, AllAccents, NoVoices(), NoVoices()));
    }
}
