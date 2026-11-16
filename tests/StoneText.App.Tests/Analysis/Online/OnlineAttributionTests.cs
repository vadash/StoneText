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

        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string> { [0] = "S001" });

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

        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string>
            {
                [0] = "S001",
                [2] = "S999",
                [4] = "S002",
            });

        Assert.Equal(["Alice", "System"], result.Characters.Select(character => character.CharacterId).ToArray());
        Assert.Equal([spans[0]], result.Characters[0].Spans);
        Assert.Equal([spans[4]], result.Characters[1].Spans);
        Assert.Equal(1, result.Characters[1].PassageCount);
        Assert.Equal([spans[1], spans[2], spans[3]], result.UnknownSpans);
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
        var assignments = new Dictionary<int, string>
        {
            [4] = "S001",
            [0] = "S001",
            [2] = "S001",
            [1] = "S001",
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

        AnalysisResult result = OnlineAttribution.Build(
            sentences,
            roster,
            new Dictionary<int, string> { [0] = "S001", [1] = "S002", [2] = "S002" });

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
                new Dictionary<int, string> { [0] = "S999" }));
        Assert.DoesNotContain("block", unknown.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NameToCode_owns_the_zero_padded_roster_codes_in_roster_order()
    {
        IReadOnlyList<OnlineCharacter> roster =
        [
            new("Alice", ["Alice"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);

        Assert.Equal(
            [("Alice", "S001"), ("Bob", "S002")],
            nameToCode.Select(entry => (entry.Key, entry.Value)).ToArray());
    }
}
