using StoneText.App.Analysis;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverMatchingTests
{
    [Theory]
    [InlineData("The Tom Sawyer.", "tom sawyer")]
    [InlineData("  THE   TOM   SAWYER ", "tom sawyer")]
    [InlineData("Tom's", "tom")]
    [InlineData("Tom’s", "tom")]
    [InlineData("\"Tom Sawyer\"", "tom sawyer")]
    [InlineData("Senior (ch. 3)", "senior")]
    [InlineData("Dad (ch.1-12)", "dad")]
    [InlineData("Tom (#2)", "tom")]
    [InlineData("Tom (ch. 3) (#2)", "tom")]
    [InlineData("Tom (ch. x)", "tom (ch. x")]
    [InlineData("..., Tom  Sawyer !", "tom sawyer")]
    [InlineData("...", "")]
    [InlineData("   ", "")]
    public void NormalizeName_folds_case_punctuation_article_possessive_and_spacing(string input, string expected) =>
        Assert.Equal(expected, CarryOverMatching.NormalizeName(input));

    [Fact]
    public void Identical_display_names_match_exactly_without_ambiguity()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "  THE   TOM   SAWYER ", 100)),
            Source([Previous("1", "Tom Sawyer", 100)])));

        Assert.Equal("2", match.CharacterId);
        Assert.Equal("1", match.Previous.CharacterId);
        Assert.Equal(CarryOverBand.Exact, match.Band);
        Assert.False(match.Ambiguous);
    }

    [Fact]
    public void Chapter_suffixed_display_names_match_their_plain_names_exactly()
    {
        CarryOverMatch suffixed = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Senior (ch. 3)", 100)),
            Source([Previous("1", "Senior", 100)])));
        Assert.Equal(CarryOverBand.Exact, suffixed.Band);

        CarryOverMatch plain = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Senior", 100)),
            Source([Previous("1", "Senior (ch. 3) (#2)", 100)])));
        Assert.Equal(CarryOverBand.Exact, plain.Band);
    }

    [Fact]
    public void A_display_name_in_the_other_rows_aliases_is_alias_evidence()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Huck", 100)),
            Source([Previous("1", "Huckleberry", 100, "Huck")])));

        Assert.Equal(CarryOverBand.Alias, match.Band);
    }

    [Fact]
    public void A_shared_distinctive_alias_matches_as_alias()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Huckleberry", 100, "Huck Finn")),
            Source([Previous("1", "Finn", 100, "huck finn")])));

        Assert.Equal(CarryOverBand.Alias, match.Band);
    }

    [Theory]
    [InlineData("Tom", "Tom Sawyer")]
    [InlineData("Tom Sawyer", "Tom")]
    public void Partial_token_matches_never_recommend(string newName, string previousName)
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", newName, 100)),
            Source([Previous("1", previousName, 100)])));
    }

    [Fact]
    public void Generic_titles_and_relationship_aliases_never_establish_identity()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Alice", 100, "Captain")),
            Source([Previous("1", "Bob", 100, "captain")])));
    }

    [Fact]
    public void One_previous_row_seeds_only_the_highest_ranked_destination_and_flags_the_conflict()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("2", "Tom", 100), New("3", "Tom", 50)),
            Source([Previous("1", "Tom", 100)]));

        CarryOverMatch match = Assert.Single(matches);
        Assert.Equal("2", match.CharacterId);
        Assert.Equal("1", match.Previous.CharacterId);
        Assert.True(match.Ambiguous);
    }

    [Fact]
    public void Exact_evidence_wins_over_alias_evidence_for_one_destination()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Tom", 100, "Huck")),
            Source([Previous("1", "Huck", 90), Previous("2", "Tom", 10)])));

        Assert.Equal("2", match.Previous.CharacterId);
        Assert.Equal(CarryOverBand.Exact, match.Band);
        Assert.True(match.Ambiguous);
    }

    [Fact]
    public void Duplicate_source_names_choose_the_highest_ranked_source_and_flag_the_conflict()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Tom", 100)),
            Source([Previous("1", "Tom", 20), Previous("2", "Tom", 90)])));

        Assert.Equal("2", match.Previous.CharacterId);
        Assert.True(match.Ambiguous);
    }

    [Fact]
    public void Destination_ranking_uses_passages_then_display_name()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("9", "Zed", 100), New("8", "Amy", 100), New("7", "Low", 50)),
            Source([Previous("1", "Zed", 100), Previous("2", "Amy", 100), Previous("3", "Low", 100)]));

        Assert.Equal(["8", "9", "7"], matches.Select(match => match.CharacterId));
    }

    [Fact]
    public void Static_and_unknown_placeholder_names_are_never_candidates()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(
                New("2", "Narrator", 100),
                New("3", "Fallback female", 100),
                New("4", "Fallback male", 100),
                New("5", "Unknown speaker", 100),
                New("6", "Unknown (145)", 100, "Tom")),
            Source([
                Previous("1", "Narrator", 100),
                Previous("2", "Fallback female", 100),
                Previous("3", "Fallback male", 100),
                Previous("4", "Unknown speaker", 100),
                Previous("5", "Unknown (145)", 100, "Tom"),
            ])));
    }
    [Fact]
    public void An_exact_row_with_distinctive_alias_evidence_to_another_source_is_contaminated()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Meena", 100, "Vora")),
            Source([Previous("1", "Meena", 100), Previous("3", "Vora", 100)])));

        Assert.Equal("1", match.Previous.CharacterId);
        Assert.Equal(CarryOverBand.Exact, match.Band);
        Assert.True(match.Contaminated);
        Assert.True(match.Ambiguous);
    }

    [Fact]
    public void Eligibility_uses_shared_passages_and_the_destination_top_ten_boundary()
    {
        CharacterReview[] characters =
        [
            New("1", "A", 100), New("2", "B", 99), New("3", "C", 98),
            New("4", "D", 97), New("5", "E", 96), New("6", "F", 95),
            New("7", "G", 94), New("8", "H", 93), New("9", "I", 92),
            New("10", "J", 91), New("11", "K", 90), New("12", "L", 89), New("13", "M", 88),
        ];
        int[] sourcePassages = [49, 50, 10, 10, 10, 10, 10, 10, 10, 10, 50, 49, 9];
        CarriedCharacter[] previous = characters
            .Select((character, index) => Previous(character.CharacterId, character.DisplayName, sourcePassages[index]))
            .ToArray();

        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(Analysis(characters), Source(previous));

        CarryOverMatch first = matches.Single(match => match.CharacterId == "1");
        Assert.Equal((49, 1, true), (first.SharedPassages, first.DestinationRank, first.Eligible));
        Assert.Equal(
            [true, true, true, true, true, true, true, true, true, true, true, false, false],
            matches.Select(match => match.Eligible));
        Assert.Equal(10, matches.Single(match => match.CharacterId == "10").DestinationRank);
        Assert.Equal(11, matches.Single(match => match.CharacterId == "11").DestinationRank);
        Assert.Equal(12, matches.Single(match => match.CharacterId == "12").DestinationRank);
    }

    [Fact]
    public void Fewer_than_ten_destinations_all_use_the_top_ten_rank_rule()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("1", "A", 100), New("2", "B", 90), New("3", "C", 80)),
            Source([Previous("1", "A", 10), Previous("2", "B", 10), Previous("3", "C", 10)]));

        Assert.All(matches, match => Assert.True(match.Eligible));
    }
    [Fact]
    public void Every_character_role_occupies_a_rank_even_when_its_display_name_cannot_match()
    {
        CharacterReview[] characters =
        [
            New("1", "Captain", 100),
            .. Enumerable.Range(0, 10).Select(index => New((index + 2).ToString(), $"Name {index}", 90)),
        ];
        CarriedCharacter[] previous = characters
            .Select(character => Previous(character.CharacterId, character.DisplayName, 10))
            .ToArray();

        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(Analysis(characters), Source(previous));

        Assert.Equal(9, matches.Count(match => match.Eligible));
        Assert.False(matches.Single(match => match.CharacterId == "11").Eligible);
        Assert.Equal(11, matches.Single(match => match.CharacterId == "11").DestinationRank);
    }
    [Fact]
    public void Shared_passages_use_the_smaller_count_in_either_direction()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("1", "East", 60), New("2", "West", 100)),
            Source([Previous("1", "East", 100), Previous("2", "West", 60)]));

        Assert.Equal([60, 60], matches.Select(match => match.SharedPassages));
    }

    [Fact]
    public void Display_name_breaks_top_ten_passage_ties()
    {
        CharacterReview[] characters = Enumerable.Range(0, 12)
            .Select(index => New((index + 1).ToString(), ((char)('A' + index)).ToString(), 100))
            .ToArray();
        CarriedCharacter[] previous = characters
            .Select(character => Previous(character.CharacterId, character.DisplayName, 10))
            .ToArray();

        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(Analysis(characters), Source(previous));

        Assert.Equal(
            ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"],
            matches.Where(match => match.Eligible).Select(match => match.CharacterId));
    }

    [Fact]
    public void A_shared_generic_alias_does_not_contaminate_an_exact_match()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Tom", 100, "Captain")),
            Source([Previous("1", "Tom", 100, "captain")])));

        Assert.Equal(CarryOverBand.Exact, match.Band);
        Assert.False(match.Ambiguous);
        Assert.False(match.Contaminated);
    }




    [Fact]
    public void Identity_alone_is_never_evidence()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("5", "Huck", 100)),
            Source([Previous("5", "Tom", 100)])));
    }

    private static AnalysisResult Analysis(params CharacterReview[] characters) =>
        AnalysisResult.FromJson("""{"characters":[]}""", "inline").WithCharacters(characters);

    private static CharacterReview New(string id, string displayName, int passages, params string[] aliases) =>
        new(
            id,
            displayName,
            passages,
            aliases,
            [],
            [],
            [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>());

    private static CarriedCharacter Previous(string id, string displayName, int passages, params string[] aliases) =>
        new(id, displayName, aliases, "", passages);

    private static CarryOverSource Source(IReadOnlyList<CarriedCharacter> characters) =>
        new("cast.json", characters, []);
}
