using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Coarse age buckets at the automatic-casting seam: a child voice is never auto-cast to a
/// non-child character, matching ages win distinct voices, younger and older buckets widen
/// before a role blocks, and a manual assignment of a child voice stays available. Co-occurrence
/// at the same seam: when distinct voices run out, reuse avoids a voice held by a character who
/// spoke in the same scene window, deterministically for every round.
/// </summary>
public sealed class AgeCastingTests
{
    private static readonly VoiceReference ChildVoice = new("edge", "en-US-AnaNeural");
    private static readonly VoiceReference AdultVoice = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference YoungVoice = new("edge", "en-US-YoungNeural");
    private static readonly AccentSelection AllAccents = new(true, true, true);

    private sealed class FakeProvider(string providerId) : ITtsProvider
    {
        public TtsProviderDescription Describe() => new(
            providerId,
            OnlineRequired: false,
            ChunkLimitCharacters: 1000,
            NativeFormat: new TtsAudioFormat("wav", 24000, 1, bitsPerSample: 16),
            Device: null,
            RuntimeRevision: "fixture",
            UsableConcurrency: 1,
            SupportedControls: [],
            Available: true,
            AvailabilityReason: null,
            Policy: TtsProviderPolicy.None);

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            throw new NotSupportedException();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }

    private static VoiceCatalogRecord Record(VoiceReference voice, VoiceAge age) => new(
        voice,
        BuiltIn: true,
        voice.VoiceId,
        Description: null,
        VoiceGender.Unknown,
        VoiceAccent.Us,
        SourceRevision: "fixture-age",
        Available: true,
        ProblemReason: null,
        Age: age);

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) => new(
        records,
        "fixture-age",
        DateTimeOffset.UnixEpoch);

    private static CharacterReview Review(
        string id, string name, VoiceAge age, int passages = 1, SourceSpan[]? spans = null) => new(
            id,
            name,
            passages,
            [],
            [],
            spans ?? [],
            [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                [id] = new Dictionary<string, int>(),
            },
            new Dictionary<string, string> { [id] = "unknown" },
            new Dictionary<string, CastingPreference>(),
            AgeTagsByOriginalId: new Dictionary<string, string> { [id] = AgeWord(age) });

    private static string AgeWord(VoiceAge age) => age switch
    {
        VoiceAge.Child => "child",
        VoiceAge.Young => "young",
        VoiceAge.Adult => "adult",
        VoiceAge.Elderly => "elderly",
        _ => "unknown",
    };

    private static CastRole Role(CharacterReview row) => new(
        CastRoleKind.Character,
        row.CharacterId,
        row.DisplayName,
        row.PassageCount,
        row.Preference,
        row.PreferenceSource,
        Age: row.Age);

    private static CastingPass Pass(int round = 1) => new(
        AllAccents,
        new HashSet<VoiceReference>(),
        ExcludedProviders: null,
        round,
        new Dictionary<string, VoiceReference>(),
        new HashSet<VoiceReference>());

    private static AutomaticCasting.CastingPlan Plan(
        AnalysisResult analysis,
        IReadOnlyList<CastRole> candidates,
        TtsCatalogResult catalog,
        IReadOnlyDictionary<string, CastAssignment>? assignments = null,
        int round = 1) =>
        AutomaticCasting.Plan(
            analysis,
            candidates,
            assignments ?? new Dictionary<string, CastAssignment>(),
            catalog,
            Pass(round));

    [Fact]
    public void An_adult_character_is_never_auto_cast_a_child_voice()
    {
        CharacterReview adult = Review("1", "Adult", VoiceAge.Adult);
        AnalysisResult analysis = AnalysisResult.FromRows([adult], []);

        AutomaticCasting.CastingPlan plan = Plan(
            analysis, [Role(adult)], Catalog(Record(ChildVoice, VoiceAge.Child)));

        Assert.Empty(plan.Filled);
        Assert.Single(plan.Blocked);
    }

    [Fact]
    public void An_adult_character_takes_the_adult_voice_over_the_child_voice()
    {
        CharacterReview adult = Review("1", "Adult", VoiceAge.Adult);
        AnalysisResult analysis = AnalysisResult.FromRows([adult], []);

        AutomaticCasting.CastingPlan plan = Plan(
            analysis,
            [Role(adult)],
            Catalog(Record(ChildVoice, VoiceAge.Child), Record(AdultVoice, VoiceAge.Adult)));

        Assert.Equal(AdultVoice, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_child_character_takes_the_child_voice_and_the_adult_takes_the_adult()
    {
        CharacterReview child = Review("1", "Kid", VoiceAge.Child, passages: 5);
        CharacterReview adult = Review("2", "Adult", VoiceAge.Adult, passages: 4);
        AnalysisResult analysis = AnalysisResult.FromRows([child, adult], []);

        AutomaticCasting.CastingPlan plan = Plan(
            analysis,
            [Role(child), Role(adult)],
            Catalog(Record(AdultVoice, VoiceAge.Adult), Record(ChildVoice, VoiceAge.Child)));

        Assert.Equal(2, plan.Filled.Count);
        Assert.Equal(ChildVoice, plan.Filled.Single(entry => entry.Role.CharacterId == "1").Voice);
        Assert.Equal(AdultVoice, plan.Filled.Single(entry => entry.Role.CharacterId == "2").Voice);
    }

    [Fact]
    public void A_young_character_widens_to_an_adult_voice_before_blocking()
    {
        CharacterReview young = Review("1", "Young", VoiceAge.Young);
        AnalysisResult analysis = AnalysisResult.FromRows([young], []);

        AutomaticCasting.CastingPlan plan = Plan(
            analysis, [Role(young)], Catalog(Record(AdultVoice, VoiceAge.Adult)));

        Assert.Equal(AdultVoice, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_child_character_falls_back_to_an_adult_voice_when_no_child_voice_exists()
    {
        CharacterReview child = Review("1", "Kid", VoiceAge.Child);
        AnalysisResult analysis = AnalysisResult.FromRows([child], []);

        AutomaticCasting.CastingPlan plan = Plan(
            analysis, [Role(child)], Catalog(Record(AdultVoice, VoiceAge.Adult)));

        Assert.Equal(AdultVoice, Assert.Single(plan.Filled).Voice);
    }

    [Fact]
    public void A_child_voice_stays_manually_assignable_to_an_adult_role()
    {
        CharacterReview adult = Review("1", "Adult", VoiceAge.Adult);
        CastRole role = Role(adult);
        TtsCatalogResult catalog = Catalog(Record(ChildVoice, VoiceAge.Child));
        var snapshot = new CastSnapshot(
            [role],
            [new CastRoleState(role, null, null)],
            new CastReadiness(false, []),
            0,
            catalog,
            AllAccents);
        var providers = new TtsProviderRegistry(new FakeProvider("edge"));

        Assert.Null(CastingEligibility.Refusal(role, ChildVoice, snapshot, providers));
        Assert.Equal(
            VoiceMarkKind.Eligible,
            CastingEligibility.Mark(role, ChildVoice, snapshot, providers).Kind);
    }

    [Fact]
    public void Reuse_never_takes_a_co_occurring_holders_voice_when_another_voice_exists()
    {
        // Adam (id 1) and Cara (id 3) speak together in chapter 0; Ben (id 2) speaks only in
        // chapter 1. Both voices are already held by non-candidates, so Cara's plan is pure
        // reuse: she must take Ben's voice in every round, never Adam's.
        CharacterReview adam = Review(
            "1", "Adam", VoiceAge.Unknown, passages: 20,
            spans: [new SourceSpan(0, 0, 10), new SourceSpan(0, 30, 40)]);
        CharacterReview ben = Review(
            "2", "Ben", VoiceAge.Unknown, passages: 15,
            spans: [new SourceSpan(1, 0, 10)]);
        CharacterReview cara = Review(
            "3", "Cara", VoiceAge.Unknown, passages: 10,
            spans: [new SourceSpan(0, 10, 20), new SourceSpan(0, 40, 50)]);
        AnalysisResult analysis = AnalysisResult.FromRows([adam, ben, cara], []);
        var assignments = new Dictionary<string, CastAssignment>
        {
            ["1"] = new CastAssignment(AdultVoice, VoiceProvenance.Manual),
            ["2"] = new CastAssignment(YoungVoice, VoiceProvenance.Manual),
        };
        TtsCatalogResult catalog = Catalog(
            Record(AdultVoice, VoiceAge.Unknown),
            Record(YoungVoice, VoiceAge.Unknown));

        foreach (int round in Enumerable.Range(1, 8))
        {
            AutomaticCasting.CastingPlan plan = Plan(
                analysis, [Role(cara)], catalog, assignments, round);

            Assert.Equal(YoungVoice, Assert.Single(plan.Filled).Voice);
        }
    }

    [Fact]
    public void The_same_round_replays_the_same_co_occurring_cast()
    {
        CharacterReview adam = Review(
            "1", "Adam", VoiceAge.Unknown, passages: 20,
            spans: [new SourceSpan(0, 0, 10), new SourceSpan(0, 30, 40)]);
        CharacterReview cara = Review(
            "3", "Cara", VoiceAge.Unknown, passages: 10,
            spans: [new SourceSpan(0, 10, 20), new SourceSpan(0, 40, 50)]);
        AnalysisResult analysis = AnalysisResult.FromRows([adam, cara], []);
        var assignments = new Dictionary<string, CastAssignment>
        {
            ["1"] = new CastAssignment(AdultVoice, VoiceProvenance.Manual),
        };
        TtsCatalogResult catalog = Catalog(
            Record(AdultVoice, VoiceAge.Unknown),
            Record(YoungVoice, VoiceAge.Unknown));

        string[] first = Plan(analysis, [Role(cara)], catalog, assignments, round: 3)
            .Filled.Select(entry => entry.Voice.VoiceId).ToArray();
        string[] second = Plan(analysis, [Role(cara)], catalog, assignments, round: 3)
            .Filled.Select(entry => entry.Voice.VoiceId).ToArray();

        Assert.Equal(first, second);
    }

    [Fact]
    public void A_remembered_system_voice_applies_to_the_system_character_role()
    {
        CharacterReview system = Review("System", "System", VoiceAge.Unknown, passages: 3);
        CastRole systemRole = Role(system);
        VoiceReference systemVoice = new("edge", "en-US-SystemNeural");
        TtsCatalogResult catalog = Catalog(Record(systemVoice, VoiceAge.Unknown));
        var providers = new TtsProviderRegistry(new FakeProvider("edge"));

        IReadOnlyDictionary<string, CastAssignment> applied = CastReset.ApplyRemembered(
            new Dictionary<string, CastAssignment>(),
            [systemRole],
            [new RememberedVoice("system", "edge", "en-US-SystemNeural")],
            catalog,
            providers);

        Assert.Equal(systemVoice, applied["System"].Voice);
    }
}
