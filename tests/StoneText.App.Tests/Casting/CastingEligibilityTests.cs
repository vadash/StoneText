using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The eligible-voice module directly: one pass input answers every preference's pool under the
/// accent selection, the multilingual mark, the banned voices, the reserved voices, and the
/// excluded providers in force. Manual assignment is never eligibility, and the caller supplies
/// which reservations this query honours, so a plan's static reservation and the picker's
/// fallback-only reservation stay distinct meanings of "reserved".
/// </summary>
public sealed partial class CastingEligibilityTests
{
    private static readonly VoiceReference FemaleUs = new("edge", "en-US-FemaleNeural");
    private static readonly VoiceReference MaleUs = new("edge", "en-US-MaleNeural");
    private static readonly VoiceReference FemaleUk = new("edge", "en-GB-FemaleNeural");
    private static readonly VoiceReference UnknownUs = new("edge", "en-US-UnknownNeural");
    private static readonly VoiceReference MultiUs = new("edge", "en-US-AvaMultilingualNeural");
    private static readonly VoiceReference ReservedVoice = new("phonon", "reserved-voice");
    private static readonly VoiceReference OmniVoice = new("omnivoice", "omni-male");

    private static readonly AccentSelection UsOnly = new(true, false, false);
    private static readonly AccentSelection UkOnly = new(false, true, false);
    private static readonly AccentSelection AllAccents = new(true, true, true);

    private static readonly CastingPreference[] OfferPreferences =
    [
        CastingPreference.Unrestricted,
        CastingPreference.Male,
        CastingPreference.Female,
    ];

    private static readonly AnalysisResult TwoCharacters = AnalysisResult.FromJson(
        """
        {"characters":[
          {"character_id":"1","display_name":"Tom","passage_count":2,"pronouns":{"he":2},"spans":[]},
          {"character_id":"2","display_name":"Anna","passage_count":1,"pronouns":{"she":2},"spans":[]}
        ]}
        """,
        "inline");

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] extra) => new(
        [
            Record(FemaleUs, VoiceGender.Female, VoiceAccent.Us),
            Record(MaleUs, VoiceGender.Male, VoiceAccent.Us),
            Record(FemaleUk, VoiceGender.Female, VoiceAccent.Uk),
            Record(UnknownUs, VoiceGender.Unknown, VoiceAccent.Unknown),
            Record(MultiUs, VoiceGender.Female, VoiceAccent.Us, multilingual: true),
            Record(ReservedVoice, VoiceGender.Female, VoiceAccent.Us),
            Record(OmniVoice, VoiceGender.Male, VoiceAccent.Us),
            .. extra,
        ],
        "fixture-casting-eligibility",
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
            SourceRevision: "fixture-casting-eligibility",
            Available: true,
            ProblemReason: null,
            Multilingual: multilingual);

    private static CastRole Character(string id, string name, int passages, CastingPreference? preference) =>
        new(CastRoleKind.Character, id, name, passages, preference);

    private static HashSet<VoiceReference> NoVoices() => [];

    private static Dictionary<string, VoiceReference> NoHints() => new();

    private static CastingPass Pass(
        AccentSelection accents,
        IReadOnlySet<VoiceReference>? banned = null,
        IReadOnlySet<string>? excludedProviders = null,
        IReadOnlySet<VoiceReference>? reserved = null,
        int round = 1) => new(
            accents,
            banned ?? NoVoices(),
            excludedProviders,
            round,
            NoHints(),
            reserved ?? NoVoices());

    private static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Pools(
        TtsCatalogResult? catalog,
        CastingPass pass) => CastingEligibility.Pools(catalog, OfferPreferences, pass);

    [Fact]
    public void The_accent_selection_narrows_every_pool()
    {
        TtsCatalogResult catalog = Catalog();

        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> us = Pools(catalog, Pass(UsOnly));

        Assert.Contains(FemaleUs, us[CastingPreference.Female]);
        Assert.DoesNotContain(FemaleUk, us[CastingPreference.Female]);
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> uk = Pools(catalog, Pass(UkOnly));
        Assert.Contains(FemaleUk, uk[CastingPreference.Female]);
        Assert.DoesNotContain(FemaleUs, uk[CastingPreference.Female]);
    }

    [Fact]
    public void A_banned_reserved_or_multilingual_voice_leaves_every_pool()
    {
        var banned = new HashSet<VoiceReference> { FemaleUs };
        var reserved = new HashSet<VoiceReference> { ReservedVoice };

        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> pools =
            Pools(Catalog(), Pass(AllAccents, banned, reserved: reserved));

        foreach (IReadOnlyList<VoiceReference> pool in pools.Values)
        {
            Assert.DoesNotContain(FemaleUs, pool);
            Assert.DoesNotContain(ReservedVoice, pool);
            Assert.DoesNotContain(MultiUs, pool);
        }
    }

    [Fact]
    public void An_excluded_provider_leaves_every_pool_without_regard_to_case()
    {
        foreach (string excluded in new[] { "omnivoice", "OMNIVOICE" })
        {
            IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> pools =
                Pools(Catalog(), Pass(AllAccents, excludedProviders: new HashSet<string> { excluded }));

            Assert.All(pools.Values, pool => Assert.DoesNotContain(OmniVoice, pool));
        }
    }

    [Fact]
    public void An_unknown_gender_voice_serves_only_the_unrestricted_pool()
    {
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> pools =
            Pools(Catalog(), Pass(AllAccents));

        Assert.Contains(UnknownUs, pools[CastingPreference.Unrestricted]);
        Assert.DoesNotContain(UnknownUs, pools[CastingPreference.Male]);
        Assert.DoesNotContain(UnknownUs, pools[CastingPreference.Female]);
    }

    [Fact]
    public void A_male_gender_tag_preference_holds_only_male_voices()
    {
        var review = new CharacterReview(
            "1",
            "Tom",
            2,
            [],
            [],
            [],
            ["1"],
            new Dictionary<string, IReadOnlyDictionary<string, int>> { ["1"] = new Dictionary<string, int>() },
            new Dictionary<string, string> { ["1"] = "male" },
            new Dictionary<string, CastingPreference>());
        AnalysisResult analysis = AnalysisResult.FromRows([review], []);
        CharacterReview row = Assert.Single(analysis.Characters);
        CastRole role = Character(row.CharacterId, row.DisplayName, row.PassageCount, row.Preference);

        Assert.Equal(CastingPreference.Male, row.Preference);
        Assert.Equal(CastingPreference.Male, role.Preference);
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> pools =
            CastingEligibility.Pools(Catalog(), [CastingPreference.Male], Pass(AllAccents));

        Assert.Equal(new[] { MaleUs, OmniVoice }, pools[CastingPreference.Male]);
    }

    [Fact]
    public void An_excluded_provider_stays_out_of_the_plan_while_the_picker_offer_lists_it()
    {
        TtsCatalogResult catalog = new(
            [Record(OmniVoice, VoiceGender.Male, VoiceAccent.Us)],
            "fixture-excluded-provider",
            DateTimeOffset.UnixEpoch);
        CastRole role = Character("1", "Tom", 2, CastingPreference.Unrestricted);

        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            TwoCharacters,
            [role],
            new Dictionary<string, CastAssignment>(),
            catalog,
            Pass(AllAccents, excludedProviders: new HashSet<string> { "omnivoice" }));

        Assert.Empty(plan.Filled);
        Assert.Single(plan.Blocked);
        Assert.Contains(
            OmniVoice,
            AutomaticCasting.Offer(catalog, Pass(AllAccents))[CastingPreference.Unrestricted]);
    }

    [Fact]
    public void A_narrator_held_voice_leaves_the_plan_pools_but_stays_in_the_picker_offer()
    {
        var narratorVoice = new VoiceReference("edge", "en-US-NarratorNeural");
        TtsCatalogResult catalog = new(
            [Record(narratorVoice, VoiceGender.Male, VoiceAccent.Us)],
            "fixture-narrator-reservation",
            DateTimeOffset.UnixEpoch);
        CastRole role = Character("1", "Tom", 2, CastingPreference.Unrestricted);

        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            TwoCharacters,
            [role],
            new Dictionary<string, CastAssignment>(),
            catalog,
            Pass(AllAccents, reserved: new HashSet<VoiceReference> { narratorVoice }));

        Assert.Empty(plan.Filled);
        Assert.Single(plan.Blocked);
        Assert.Contains(
            narratorVoice,
            AutomaticCasting.Offer(catalog, Pass(AllAccents))[CastingPreference.Unrestricted]);
    }

    private static readonly VoiceReference CustomFr = new("phonon", "custom-cherie");
    private static readonly VoiceReference CustomUnknown = new("phonon", "custom-noir");

    private static VoiceCatalogRecord CustomRecord(
        VoiceReference voice,
        VoiceGender gender,
        VoiceAccent accent,
        string? accentCode = null) => new(
            voice,
            BuiltIn: false,
            voice.VoiceId,
            Description: "a custom voice",
            gender,
            accent,
            SourceRevision: "fixture-custom-catalog",
            Available: true,
            ProblemReason: null,
            AccentCode: accentCode);

    private static readonly AccentSelection NoAccents = new(false, false, false);

    [Fact]
    public void Custom_voices_stay_in_every_pool_when_every_accent_box_is_off()
    {
        TtsCatalogResult catalog = Catalog(
            CustomRecord(CustomFr, VoiceGender.Female, VoiceAccent.Unknown, "FR"),
            CustomRecord(CustomUnknown, VoiceGender.Male, VoiceAccent.Unknown));

        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> pools =
            Pools(catalog, Pass(NoAccents));

        Assert.Contains(CustomFr, pools[CastingPreference.Unrestricted]);
        Assert.Contains(CustomUnknown, pools[CastingPreference.Unrestricted]);
        Assert.Contains(CustomFr, pools[CastingPreference.Female]);
        // Built-in rows still obey the selection: an unknown-accent built-in voice leaves.
        Assert.DoesNotContain(UnknownUs, pools[CastingPreference.Unrestricted]);
        Assert.DoesNotContain(FemaleUs, pools[CastingPreference.Unrestricted]);
    }

    [Fact]
    public void A_custom_voice_skips_only_the_accent_check_in_its_drop_reason()
    {
        Assert.Null(CastingEligibility.IneligibleVoiceReason(
            CustomRecord(CustomFr, VoiceGender.Female, VoiceAccent.Unknown, "FR"),
            CastingPreference.Unrestricted,
            NoAccents,
            NoVoices()));
        Assert.Contains(
            "outside the accent selection",
            CastingEligibility.IneligibleVoiceReason(
                Record(UnknownUs, VoiceGender.Female, VoiceAccent.Unknown),
                CastingPreference.Unrestricted,
                NoAccents,
                NoVoices()));
        // The accent rule is the only one a custom voice bypasses; ban and gender still read.
        Assert.Contains(
            "banned",
            CastingEligibility.IneligibleVoiceReason(
                CustomRecord(CustomFr, VoiceGender.Female, VoiceAccent.Unknown, "FR"),
                CastingPreference.Unrestricted,
                NoAccents,
                new HashSet<VoiceReference> { CustomFr }));
        Assert.Contains(
            "casting preference",
            CastingEligibility.IneligibleVoiceReason(
                CustomRecord(CustomUnknown, VoiceGender.Male, VoiceAccent.Unknown),
                CastingPreference.Female,
                NoAccents,
                NoVoices()));
    }
}
