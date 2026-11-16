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
    [InlineData("..., Tom  Sawyer !", "tom sawyer")]
    [InlineData("...", "")]
    [InlineData("   ", "")]
    public void NormalizeName_folds_case_punctuation_article_possessive_and_spacing(string input, string expected) =>
        Assert.Equal(expected, CarryOverMatching.NormalizeName(input));

    [Fact]
    public void Article_possessive_and_spacing_variants_match_exactly()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "The Tom's")),
            Source([Previous("1", "Tom")])));

        Assert.Equal(CarryOverBand.Exact, match.Band);
    }

    [Fact]
    public void Identical_display_names_match_exactly_without_ambiguity()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "  THE   TOM   SAWYER ")),
            Source([Previous("1", "Tom Sawyer")])));

        Assert.Equal("2", match.CharacterId);
        Assert.Equal("1", match.Previous.CharacterId);
        Assert.Equal(CarryOverBand.Exact, match.Band);
        Assert.False(match.Ambiguous);
    }

    [Fact]
    public void A_display_name_in_the_other_rows_aliases_matches_exactly()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Huck")),
            Source([Previous("1", "Huckleberry", "Huck")])));

        Assert.Equal(CarryOverBand.Exact, match.Band);
    }

    [Fact]
    public void A_shared_alias_key_matches_as_alias()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Huckleberry", "Huck   Finn.")),
            Source([Previous("1", "Finn", "huck finn")])));

        Assert.Equal(CarryOverBand.Alias, match.Band);
    }

    [Theory]
    [InlineData("Tom", "Tom Sawyer")]
    [InlineData("Tom Sawyer", "Tom")]
    public void A_key_contained_in_another_token_sequence_matches_partially(string newName, string previousName)
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", newName)),
            Source([Previous("1", previousName)])));

        Assert.Equal(CarryOverBand.Partial, match.Band);
    }

    [Fact]
    public void A_typo_or_one_letter_difference_never_matches()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Tom")),
            Source([Previous("1", "Tim")])));

        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Tom")),
            Source([Previous("1", "Tomas")])));
    }

    [Fact]
    public void Unknown_placeholder_on_the_new_side_never_matches()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Unknown (145)")),
            Source([Previous("1", "unknown (145)")])));

        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Unknown (145)", "Tom")),
            Source([Previous("1", "Tom")])));
    }

    [Fact]
    public void Unknown_placeholder_on_the_previous_side_never_matches_and_its_aliases_do_not_rescue_it()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "Tom")),
            Source([Previous("1", "Unknown (145)", "Tom")])));
    }

    [Fact]
    public void One_previous_row_can_seed_two_new_rows()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("2", "Tom", 2), New("3", "Tom", 1)),
            Source([Previous("1", "Tom", 5)]));

        Assert.Equal(2, matches.Count);
        Assert.All(matches, match => Assert.Equal("1", match.Previous.CharacterId));
        Assert.Equal(["2", "3"], matches.Select(match => match.CharacterId));
    }

    [Fact]
    public void Manual_provenance_beats_a_higher_old_passage_count()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("9", "Tom")),
            Source(
                [Previous("1", "Tom", 20), Previous("2", "Tom", 1)],
                [new CarriedAssignment("narrator", "2", "provider", "voice", "MANUAL")])));

        Assert.Equal("2", match.Previous.CharacterId);
    }

    [Fact]
    public void Higher_old_passage_count_breaks_a_tie_without_manual_provenance()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("9", "Tom")),
            Source([Previous("1", "Tom", 4), Previous("2", "Tom", 9)])));

        Assert.Equal("2", match.Previous.CharacterId);
    }

    [Fact]
    public void Numeric_identity_compares_by_value_not_text()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("9", "Tom")),
            Source([Previous("10", "Tom"), Previous("2", "Tom")])));

        Assert.Equal("2", match.Previous.CharacterId);
    }

    [Fact]
    public void Numeric_identity_sorts_before_a_non_numeric_one()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("9", "Tom")),
            Source([Previous("alpha", "Tom"), Previous("2", "Tom")])));

        Assert.Equal("2", match.Previous.CharacterId);
    }

    [Fact]
    public void Two_candidates_for_one_new_row_flag_it_ambiguous()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("9", "Tom")),
            Source([Previous("1", "Tom"), Previous("2", "Tom")])));

        Assert.True(match.Ambiguous);
    }

    [Fact]
    public void One_previous_row_matching_two_new_rows_flags_both()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("2", "Tom", 2), New("3", "Tom", 1)),
            Source([Previous("1", "Tom")]));

        Assert.Equal(2, matches.Count);
        Assert.All(matches, match => Assert.True(match.Ambiguous));
    }

    [Fact]
    public void A_clean_one_to_one_match_is_not_ambiguous()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Tom")),
            Source([Previous("1", "Tom")])));

        Assert.False(match.Ambiguous);
    }

    [Fact]
    public void Identity_alone_is_never_evidence()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("5", "Huck")),
            Source([Previous("5", "Tom")])));
    }

    [Fact]
    public void Equal_names_match_across_different_ids()
    {
        CarryOverMatch match = Assert.Single(CarryOverMatching.Match(
            Analysis(New("2", "Tom")),
            Source([Previous("1", "Tom")])));

        Assert.Equal("1", match.Previous.CharacterId);
    }

    [Fact]
    public void Match_keeps_analysis_order_and_omits_unmatched_rows()
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(
            Analysis(New("11", "Tom", 3), New("12", "Nobody", 2), New("13", "Huck", 1)),
            Source([Previous("21", "Huck"), Previous("22", "Tom")]));

        Assert.Equal(["11", "13"], matches.Select(match => match.CharacterId));
        Assert.Equal([CarryOverBand.Exact, CarryOverBand.Exact], matches.Select(match => match.Band));
    }

    [Fact]
    public void Blank_names_have_no_key_and_never_match()
    {
        Assert.Empty(CarryOverMatching.Match(
            Analysis(New("2", "...")),
            Source([Previous("1", "???")])));
    }

    private static AnalysisResult Analysis(params CharacterReview[] characters) =>
        AnalysisResult.FromJson("""{"characters":[]}""", "inline").WithCharacters(characters);

    private static CharacterReview New(string id, string displayName, params string[] aliases) =>
        New(id, displayName, 0, aliases);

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

    private static CarriedCharacter Previous(string id, string displayName, params string[] aliases) =>
        Previous(id, displayName, 0, aliases);

    private static CarriedCharacter Previous(string id, string displayName, int passages, params string[] aliases) =>
        new(id, displayName, aliases, "", passages);

    private static CarryOverSource Source(
        IReadOnlyList<CarriedCharacter> characters,
        IReadOnlyList<CarriedAssignment>? assignments = null) =>
        new("cast.json", characters, assignments ?? []);
}
