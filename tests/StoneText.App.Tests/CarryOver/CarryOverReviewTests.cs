using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverReviewTests
{
    private static readonly VoiceReference Voice = new("edge", "en-US-VoiceNeural");
    private static readonly VoiceReference Banned = new("edge", "en-US-BannedNeural");
    private static readonly VoiceReference UnknownAccent = new("edge", "de-DE-OtherNeural");
    private static readonly VoiceReference Female = new("edge", "en-US-FemaleNeural");
    private static readonly VoiceReference Held = new("edge", "en-US-HeldNeural");
    private static readonly VoiceReference ChildVoice = new("edge", "en-US-AnaNeural");

    [Fact]
    public void Exact_safe_voice_is_certain_and_alias_safe_voice_is_selectable_uncertain()
    {
        AnalysisResult analysis = Analysis(
            Character("1", "Tom", 100),
            Character("2", "Huckleberry", 90, aliases: ["Huck"]));
        CarryOverSource source = Source(
            [Previous("1", "Tom", 100), Previous("2", "Finn", 100, "Huck")],
            [Assignment("1", Voice), Assignment("2", Voice)]);

        CarryOverReview review = Build(analysis, source);
        CarryOverCandidate exact = review.Candidates.Single(row => row.CharacterId == "1");
        CarryOverCandidate alias = review.Candidates.Single(row => row.CharacterId == "2");
        Assert.True(exact.IsCertain);
        Assert.True(exact.CanSelect);
        Assert.False(alias.IsCertain);
        Assert.True(alias.CanSelect);
        Assert.All(review.Candidates, row => Assert.False(row.Selected));
        Assert.True(review.Pending);
    }

    [Fact]
    public void Contaminated_exact_and_ambiguous_rows_are_uncertain_but_selectable()
    {
        AnalysisResult analysis = Analysis(
            Character("1", "Meena", 100, aliases: ["Vora"]),
            Character("2", "Tom", 90),
            Character("3", "Tom", 80));
        CarryOverSource source = Source(
            [Previous("1", "Meena", 100), Previous("2", "Vora", 100), Previous("3", "Tom", 100)],
            [Assignment("1", Voice), Assignment("2", Voice), Assignment("3", Voice)]);

        CarryOverReview review = Build(analysis, source);

        Assert.All(review.Candidates, row =>
        {
            Assert.False(row.IsCertain);
            Assert.True(row.CanSelect);
            Assert.NotNull(row.ConflictReason);
        });
    }

    [Fact]
    public void Ambiguous_alias_rows_remain_uncertain_and_unselectable()
    {
        AnalysisResult analysis = Analysis(Character("1", "Huck", 100));
        CarryOverSource source = Source(
            [Previous("1", "Finn", 100, "Huck"), Previous("2", "Tom", 90, "Huck")],
            [Assignment("1", Voice), Assignment("2", Voice)]);

        CarryOverCandidate candidate = Assert.Single(Build(analysis, source).Candidates);

        Assert.Equal(CarryOverBand.Alias, candidate.MatchBand);
        Assert.True(candidate.Ambiguous);
        Assert.True(candidate.Contaminated);
        Assert.False(candidate.CanSelect);
    }

    [Fact]
    public void Manual_voice_ignores_automatic_filters_but_not_catalog_availability()
    {
        AnalysisResult analysis = Analysis(Character("1", "Tom", 100, pronouns: """{"he":2}"""));
        CarryOverSource source = Source(
            [Previous("1", "Tom", 100)],
            [Assignment("1", Banned, "manual")]);
        TtsCatalogResult catalog = Catalog(
            Record(Banned, VoiceAccent.Unknown, VoiceGender.Female),
            Record(Voice));

        CarryOverReview allowed = Build(analysis, source, catalog, new AccentSelection(true, true, false), new HashSet<VoiceReference> { Banned });
        CarryOverReview unavailable = Build(analysis, source, Catalog(Record(Voice)));

        Assert.True(allowed.Candidates.Single().CanSelect);
        Assert.False(unavailable.Candidates.Single().CanSelect);
        Assert.Contains("catalog", unavailable.Candidates.Single().ConflictReason);
    }

    [Fact]
    public void Automatic_voice_must_remain_eligible()
    {
        AnalysisResult analysis = Analysis(Character("1", "Tom", 100, pronouns: """{"he":2}"""));
        CarryOverSource source = Source(
            [Previous("1", "Tom", 100)],
            [Assignment("1", Banned, "automatic")]);
        TtsCatalogResult catalog = Catalog(Record(Banned, VoiceAccent.Unknown, VoiceGender.Female));

        CarryOverReview review = Build(analysis, source, catalog, new AccentSelection(true, true, false), new HashSet<VoiceReference> { Banned });

        Assert.False(review.Candidates.Single().CanSelect);
        Assert.Contains("banned", review.Candidates.Single().ConflictReason);
    }

    [Fact]
    public void An_automatic_child_voice_stays_eligible_for_a_child_role_but_not_an_adult_role()
    {
        AnalysisResult analysis = Analysis(
            Character("1", "Kid", 100, age: VoiceAge.Child),
            Character("2", "Adult", 90));
        CarryOverSource source = Source(
            [Previous("1", "Kid", 100), Previous("2", "Adult", 100)],
            [Assignment("1", ChildVoice, "automatic"), Assignment("2", ChildVoice, "automatic")]);
        TtsCatalogResult catalog = Catalog(Record(ChildVoice, age: VoiceAge.Child));

        CarryOverReview review = Build(analysis, source, catalog);

        CarryOverCandidate kid = review.Candidates.Single(row => row.CharacterId == "1");
        CarryOverCandidate adult = review.Candidates.Single(row => row.CharacterId == "2");
        Assert.True(kid.CanSelect);
        Assert.Null(kid.ConflictReason);
        Assert.False(adult.CanSelect);
        Assert.Contains("child voice", adult.ConflictReason);
    }

    [Fact]
    public void A_voice_held_by_another_current_role_blocks_selection()
    {
        AnalysisResult analysis = Analysis(Character("1", "Tom", 100), Character("2", "Other", 90));
        CarryOverSource source = Source([Previous("1", "Tom", 100)], [Assignment("1", Held)]);
        Dictionary<string, CastAssignment> assignments = new(StringComparer.Ordinal)
        {
            ["2"] = new(Held, VoiceProvenance.Manual),
        };

        CarryOverReview review = Build(analysis, source, Catalog(Record(Held)), assignments: assignments);

        Assert.False(review.Candidates.Single().CanSelect);
        Assert.Contains("Other", review.Candidates.Single().ConflictReason);
    }

    [Fact]
    public void Important_unmatched_source_rows_use_source_passages_and_source_top_ten_rank()
    {
        AnalysisResult analysis = Analysis(
        [
            Character("1", "Tom", 100),
            .. Enumerable.Range(4, 8).Select(index => Character(index.ToString(), $"Filler {index}", 30)),
        ]);
        CarryOverSource source = Source(
            [
                Previous("1", "Major", 50),
                Previous("2", "Boundary", 10),
                Previous("3", "Minor", 9),
                .. Enumerable.Range(4, 8).Select(index => Previous(index.ToString(), $"Filler {index}", 20)),
            ]);

        CarryOverReview review = Build(analysis, source);

        CarryOverCandidate[] issues = review.Candidates.Where(row => row.ImportantUnmatched).ToArray();
        Assert.Equal(["Major", "Boundary"], issues.Select(row => row.SourceDisplayName));
        Assert.All(issues, row => Assert.False(row.CanSelect));
    }

    [Fact]
    public void A_source_with_name_evidence_consumed_by_a_conflict_is_not_an_unmatched_issue()
    {
        AnalysisResult analysis = Analysis(Character("1", "Tom", 100), Character("2", "Tom", 90));
        CarryOverSource source = Source([Previous("1", "Tom", 100)], [Assignment("1", Voice)]);

        CarryOverReview review = Build(analysis, source, Catalog(Record(Voice)));

        Assert.Single(review.Candidates);
        Assert.False(review.Candidates.Single().ImportantUnmatched);
    }

    [Fact]
    public void A_missing_source_voice_is_uncertain_and_not_selectable()
    {
        CarryOverReview review = Build(
            Analysis(Character("1", "Tom", 100)),
            Source([Previous("1", "Tom", 100)]),
            Catalog(Record(Voice)));

        CarryOverCandidate candidate = Assert.Single(review.Candidates);
        Assert.False(candidate.IsCertain);
        Assert.False(candidate.CanSelect);
        Assert.Null(candidate.Voice);
        Assert.Contains("no voice", candidate.ConflictReason);
    }
    [Fact]
    public void An_unavailable_catalog_record_blocks_selection()
    {
        TtsCatalogResult catalog = Catalog(Record(Voice) with
        {
            Available = false,
            ProblemReason = "The voice is offline.",
        });

        CarryOverReview review = Build(
            Analysis(Character("1", "Tom", 100)),
            Source([Previous("1", "Tom", 100)], [Assignment("1", Voice)]),
            catalog);

        Assert.False(review.Candidates.Single().CanSelect);
        Assert.Equal("The voice is offline.", review.Candidates.Single().ConflictReason);
    }

    [Fact]
    public void An_unavailable_provider_blocks_even_a_manual_source_voice()
    {
        TtsProviderDescription description = ScriptedProviderDescriptions.Edge with
        {
            Available = false,
            AvailabilityReason = "Edge synthesis is not installed.",
        };
        var providers = new TtsProviderRegistry(
            new ScriptedProvider(Catalog(Record(Voice)), NoSynthesis, description));

        CarryOverReview review = Build(
            Analysis(Character("1", "Tom", 100)),
            Source([Previous("1", "Tom", 100)], [Assignment("1", Voice)]),
            providers: providers);

        Assert.False(review.Candidates.Single().CanSelect);
        Assert.Equal("Edge synthesis is not installed.", review.Candidates.Single().ConflictReason);
    }

    [Fact]
    public void A_voice_already_held_by_the_target_role_is_not_a_conflict()
    {
        Dictionary<string, CastAssignment> assignments = new(StringComparer.Ordinal)
        {
            ["1"] = new(Voice, VoiceProvenance.Manual),
        };

        CarryOverReview review = Build(
            Analysis(Character("1", "Tom", 100)),
            Source([Previous("1", "Tom", 100)], [Assignment("1", Voice)]),
            assignments: assignments);

        Assert.True(review.Candidates.Single().CanSelect);
    }

    [Fact]
    public void A_static_role_assignment_never_supplies_a_character_voice()
    {
        CarryOverSource source = Source(
            [Previous("1", "Tom", 100)],
            [new CarriedAssignment("narrator", "1", Voice.Provider, Voice.VoiceId, "manual")]);

        CarryOverReview review = Build(Analysis(Character("1", "Tom", 100)), source);

        Assert.Null(review.Candidates.Single().Voice);
        Assert.False(review.Candidates.Single().CanSelect);
    }

    [Fact]
    public void Source_top_ten_importance_uses_display_name_to_break_passage_ties()
    {
        CarryOverSource source = Source(Enumerable.Range(0, 12)
            .Select(index => Previous((index + 1).ToString(), ((char)('A' + index)).ToString(), 10))
            .ToArray());

        CarryOverReview review = Build(Analysis(Character("1", "Tom", 100)), source);

        Assert.Equal(
            ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J"],
            review.Candidates.Where(row => row.ImportantUnmatched).Select(row => row.SourceDisplayName));
    }

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over review test never synthesizes.");


    private static CarryOverReview Build(
        AnalysisResult analysis,
        CarryOverSource source,
        TtsCatalogResult? catalog = null,
        AccentSelection? accents = null,
        IReadOnlySet<VoiceReference>? banned = null,
        IReadOnlyDictionary<string, CastAssignment>? assignments = null,
        TtsProviderRegistry? providers = null)
    {
        accents ??= new AccentSelection(true, true, false);
        catalog ??= Catalog(Record(Voice));
        assignments ??= new Dictionary<string, CastAssignment>(StringComparer.Ordinal);
        CastRole[] roles =
        [
            new(CastRoleKind.Narrator, null, "Narrator", 0, null),
            new(CastRoleKind.FallbackFemale, null, "Fallback female", 0, null),
            new(CastRoleKind.FallbackMale, null, "Fallback male", 0, null),
            new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null),
            .. analysis.Characters.Select(row => new CastRole(
                CastRoleKind.Character, row.CharacterId, row.DisplayName, row.PassageCount, row.Preference, Age: row.Age)),
        ];
        CastRoleState[] states = roles.Select(role => new CastRoleState(
            role,
            assignments.GetValueOrDefault(role.RoleKey),
            Problem: null)).ToArray();
        var cast = new CastSnapshot(
            roles,
            states,
            new CastReadiness(true, []),
            0,
            catalog,
            accents);
        return CarryOverReviewBuilder.Build(analysis, source, cast, banned ?? new HashSet<VoiceReference>(), providers ?? TtsProviderRegistry.Empty);
    }

    private static AnalysisResult Analysis(params CharacterReview[] characters) =>
        AnalysisResult.FromJson("""{"characters":[]}""", "inline").WithCharacters(characters);

    private static CharacterReview Character(
        string id, string name, int passages, string pronouns = "{}", VoiceAge age = VoiceAge.Unknown, params string[] aliases) =>
        new(
            id,
            name,
            passages,
            aliases,
            [],
            [],
            [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>> { [id] = ParsePronouns(pronouns) },
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>(),
            AgeTagsByOriginalId: age == VoiceAge.Unknown
                ? null
                : new Dictionary<string, string> { [id] = VoiceAgeText.Word(age) });

    private static Dictionary<string, int> ParsePronouns(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(json)!;

    private static CarriedCharacter Previous(string id, string name, int passages, params string[] aliases) =>
        new(id, name, aliases, "", passages);

    private static CarryOverSource Source(IReadOnlyList<CarriedCharacter> characters, params CarriedAssignment[] assignments) =>
        new("cast.json", characters, assignments);

    private static CarriedAssignment Assignment(string role, VoiceReference voice, string provenance = "manual") =>
        new(role, role, voice.Provider, voice.VoiceId, provenance);

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) =>
        new(records, "revision", DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(
        VoiceReference voice,
        VoiceAccent accent = VoiceAccent.Us,
        VoiceGender gender = VoiceGender.Male,
        VoiceAge age = VoiceAge.Unknown) =>
        new(
            voice,
            BuiltIn: true,
            voice.VoiceId,
            Description: null,
            gender,
            accent,
            SourceRevision: "revision",
            Available: true,
            ProblemReason: null,
            Age: age);
}
