using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The pure online-attribution module at the splitter seam: roster codes map to exact sentence
/// spans, missing or unknown codes become narrator, the review rows carry the roster's gender
/// tag as their evidence, samples cap at three in source order, aliases keep roster order, the
/// System voice stays a character row, and zero attributed characters is a block-neutral
/// internal failure.
/// </summary>
public sealed class OnlineAttributionTests
{
    [Fact]
    public void Build_projects_the_roster_code_into_one_review_row_without_a_json_round_trip()
    {
        var spanA = new SourceSpan(0, "Text/ch01.xhtml", 0, 8);
        var spanB = new SourceSpan(0, "Text/ch01.xhtml", 9, 14);
        IReadOnlyList<SplitSentence> sentences =
        [
            new("\"Hello,\"", spanA),
            new("\"Hi.\"", spanB),
        ];
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Alice", "Al"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);
        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string> { [0] = nameToCode["Alice"] });

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.CharacterId);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal(1, alice.PassageCount);
        Assert.Equal([spanA], alice.Spans);
        Assert.Equal(["Al"], alice.Aliases);
        Assert.Equal(["\"Hello,\""], alice.Samples);
        Assert.Equal(["Alice"], alice.OriginalIds);
        Assert.Equal(new Dictionary<string, string> { ["Alice"] = "female" }, alice.GenderTagByOriginalId);
        Assert.Equal(CastingPreference.Female, alice.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alice.PreferenceSource);
        Assert.DoesNotContain(result.Characters, character => character.DisplayName == "Bob");
        Assert.Equal([spanB], result.UnknownSpans);
        Assert.Null(result.Measurements);
    }

    [Fact]
    public void Missing_and_unknown_codes_become_narrator_spans_in_sentence_order()
    {
        var spans = Enumerable.Range(0, 5)
            .Select(index => new SourceSpan(0, "Text/ch01.xhtml", index * 10, index * 10 + 5))
            .ToArray();
        IReadOnlyList<SplitSentence> sentences = spans
            .Select((span, index) => new SplitSentence($"Sentence {index}.", span))
            .ToArray();
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Alice"], "female"),
            new("System", ["System"], "female"),
        ];

        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);
        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string>
            {
                [0] = nameToCode["Alice"],
                [2] = "unknown-code",
                [4] = nameToCode["System"],
            });

        Assert.Equal(["Alice", "System"], result.Characters.Select(character => character.CharacterId).ToArray());
        Assert.Equal([spans[0]], result.Characters[0].Spans);
        Assert.Equal([spans[4]], result.Characters[1].Spans);
        Assert.Equal(1, result.Characters[1].PassageCount);
        Assert.Equal([spans[1], spans[2], spans[3]], result.UnknownSpans);
    }

    [Fact]
    public void Narrator_code_becomes_an_unknown_span()
    {
        var spans = Enumerable.Range(0, 2)
            .Select(index => new SourceSpan(0, "Text/ch01.xhtml", index * 10, index * 10 + 5))
            .ToArray();
        IReadOnlyList<SplitSentence> sentences = spans
            .Select((span, index) => new SplitSentence($"Sentence {index}.", span))
            .ToArray();
        IReadOnlyList<OnlineCharacter> roster = [new("Alice", ["Alice"], "female")];

        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string>
            {
                [0] = OnlineAttribution.NameToCode(roster)["Alice"],
                [1] = "N",
            });

        Assert.Equal("Alice", Assert.Single(result.Characters).DisplayName);
        Assert.Equal([spans[1]], result.UnknownSpans);
    }

    [Fact]
    public void Samples_cap_at_three_and_aliases_keep_roster_order()
    {
        var spans = Enumerable.Range(0, 5)
            .Select(index => new SourceSpan(0, "Text/ch01.xhtml", index * 10, index * 10 + 5))
            .ToArray();
        IReadOnlyList<SplitSentence> sentences = spans
            .Select((span, index) => new SplitSentence($"Line {index}.", span))
            .ToArray();
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Al", "Alice", "Alicia"], "female"),
        ];
        string aliceCode = OnlineAttribution.NameToCode(roster)["Alice"];
        var assignments = new Dictionary<int, string>
        {
            [4] = aliceCode,
            [0] = aliceCode,
            [2] = aliceCode,
            [1] = aliceCode,
        };

        AnalysisResult result = OnlineAttribution.Build(sentences, roster, assignments);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(4, alice.PassageCount);
        Assert.Equal(["Al", "Alicia"], alice.Aliases);
        Assert.Equal(["Line 0.", "Line 1.", "Line 2."], alice.Samples);
        Assert.Equal([spans[0], spans[1], spans[2], spans[4]], alice.Spans);
        Assert.Equal([spans[3]], result.UnknownSpans);
    }

    [Fact]
    public void Rows_rank_by_passage_count_with_the_stable_identity_tie_break()
    {
        var spanA = new SourceSpan(0, "Text/ch01.xhtml", 0, 5);
        var spanB = new SourceSpan(0, "Text/ch01.xhtml", 10, 15);
        var spanC = new SourceSpan(0, "Text/ch01.xhtml", 20, 25);
        IReadOnlyList<SplitSentence> sentences =
        [
            new("A.", spanA),
            new("B.", spanB),
            new("C.", spanC),
        ];
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Alice"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);
        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string>
            {
                [0] = nameToCode["Alice"],
                [1] = nameToCode["Bob"],
                [2] = nameToCode["Bob"],
            });

        Assert.Equal(["Bob", "Alice"], result.Characters.Select(character => character.CharacterId).ToArray());
    }

    [Fact]
    public void Zero_attributed_characters_throw_the_internal_no_attribution_failure()
    {
        IReadOnlyList<SplitSentence> sentences =
        [
            new("One.", new SourceSpan(0, "Text/ch01.xhtml", 0, 3)),
            new("Two.", new SourceSpan(0, "Text/ch01.xhtml", 4, 7)),
        ];
        IReadOnlyList<OnlineCharacter> roster = [new("Alice", ["Alice"], "female")];

        NoAttributionException empty = Assert.Throws<NoAttributionException>(
            () => OnlineAttribution.Build(sentences, roster, new Dictionary<int, string>()));
        Assert.DoesNotContain("block", empty.Message, StringComparison.OrdinalIgnoreCase);

        NoAttributionException unknown = Assert.Throws<NoAttributionException>(
            () => OnlineAttribution.Build(
                sentences,
                roster,
                new Dictionary<int, string> { [0] = "unknown-code" }));
        Assert.DoesNotContain("block", unknown.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NameToCode_mints_stable_shuffled_single_uppercase_base36_codes()
    {
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Alice"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyDictionary<string, string> first = OnlineAttribution.NameToCode(roster);
        IReadOnlyDictionary<string, string> second = OnlineAttribution.NameToCode(roster);

        Assert.Equal(["Alice", "Bob"], first.Keys.ToArray());
        Assert.Equal(first.Select(entry => entry.Value), second.Select(entry => entry.Value));
        Assert.All(first.Values, code => Assert.Matches("^[0-9A-Z]$", code));
        Assert.Equal(2, first.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("N", first.Values);
        Assert.DoesNotContain(first.Values, code => code is "S001" or "S002");
    }

    [Fact]
    public void NameToCode_widens_to_two_characters_from_thirty_six_and_never_mints_narrator()
    {
        IReadOnlyList<OnlineCharacter> roster = Enumerable.Range(0, 36)
            .Select(index => new OnlineCharacter("Character " + index, ["Character " + index], "unknown"))
            .ToArray();

        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);

        Assert.Equal(36, nameToCode.Count);
        Assert.All(nameToCode.Values, code => Assert.Matches("^[0-9A-Z]{2}$", code));
        Assert.Equal(36, nameToCode.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("N", nameToCode.Values);
    }
}
