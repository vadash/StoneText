using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>Deterministic scissors and sandwich behavior over online voted spans.</summary>
public sealed class SpanSurgeryTests
{
    [Fact]
    public void Apply_ports_the_worked_scissors_and_sandwich_examples()
    {
        CharacterReview erf = Character("Erf");
        CharacterReview protagonist = Character("Protagonist");
        CharacterReview mautMai = Character("Maut-mai");
        VotedSpan[] votedSpans =
        [
            new(new SourceSpan(0, 0, 229), erf),
            new(new SourceSpan(0, 229, 239), protagonist),
            new(new SourceSpan(1, 0, 20), mautMai),
            new(new SourceSpan(1, 30, 134), null),
            new(new SourceSpan(1, 140, 160), mautMai),
            new(new SourceSpan(4, 0, 10), protagonist),
            new(new SourceSpan(4, 20, 96), null),
            new(new SourceSpan(4, 100, 110), protagonist),
            new(new SourceSpan(6, 0, 10), mautMai),
            new(new SourceSpan(7, 0, 50), null),
            new(new SourceSpan(7, 60, 70), mautMai),
        ];

        IReadOnlyList<VotedSpan> surgered = SpanSurgery.Apply(votedSpans, []);

        string?[] expected = [null, "Protagonist", "Maut-mai", "Maut-mai", "Maut-mai",
            "Protagonist", "Protagonist", "Protagonist", "Maut-mai", null, "Maut-mai"];
        Assert.Equal(expected, surgered.Select(span => span.Character?.CharacterId).ToArray());
    }

    [Fact]
    public void Apply_cuts_only_at_or_above_the_floor_and_requires_strict_quote_overlap()
    {
        CharacterReview alice = Character("Alice");
        CharacterReview bob = Character("Bob");
        VotedSpan[] votedSpans =
        [
            new(new SourceSpan(0, 0, 100), alice),
            new(new SourceSpan(1, 0, 99), alice),
            new(new SourceSpan(2, 100, 200), bob),
            new(new SourceSpan(3, 100, 200), bob),
            new(new SourceSpan(4, 100, 200), bob),
            new(new SourceSpan(5, 0, 100), alice),
        ];
        SourceSpan[] quoteSpans =
        [
            new(2, 200, 300),
            new(3, 0, 100),
            new(4, 150, 250),
            new(6, 0, 200),
        ];

        IReadOnlyList<VotedSpan> surgered = SpanSurgery.Apply(votedSpans, quoteSpans);

        string?[] expected = [null, "Alice", null, null, "Bob", null];
        Assert.Equal(expected, surgered.Select(span => span.Character?.CharacterId).ToArray());
    }

    [Fact]
    public void Apply_keeps_every_judged_quote_vote_identical()
    {
        CharacterReview alice = Character("Alice");
        CharacterReview bob = Character("Bob");
        CharacterReview protagonist = Character("Protagonist");
        CharacterReview dan = Character("Dan");
        SourceSpan[] quoteSpans =
        [
            new(0, 10, 30),
            new(0, 120, 140),
            new(0, 250, 270),
            new(0, 650, 670),
        ];
        VotedSpan[] votedSpans =
        [
            new(new SourceSpan(0, 0, 50), alice),
            new(new SourceSpan(0, 60, 100), null),
            new(new SourceSpan(0, 110, 160), alice),
            new(new SourceSpan(0, 200, 349), bob),
            new(new SourceSpan(0, 400, 600), dan),
            new(new SourceSpan(0, 645, 655), protagonist),
        ];
        string?[] votesBefore = QuoteVotes(votedSpans, quoteSpans);

        IReadOnlyList<VotedSpan> surgered = SpanSurgery.Apply(votedSpans, quoteSpans);

        Assert.Equal(votesBefore, QuoteVotes(surgered, quoteSpans));
    }

    [Fact]
    public void Apply_does_not_absorb_a_quote_overlapping_unknown_middle()
    {
        CharacterReview alice = Character("Alice");
        var quote = new SourceSpan(0, 20, 30);
        VotedSpan[] votedSpans =
        [
            new(new SourceSpan(0, 0, 10), alice),
            new(new SourceSpan(0, 15, 35), null),
            new(new SourceSpan(0, 40, 50), alice),
        ];

        IReadOnlyList<VotedSpan> surgered = SpanSurgery.Apply(votedSpans, [quote]);

        Assert.Null(surgered[1].Character);
    }

    private static string?[] QuoteVotes(
        IReadOnlyList<VotedSpan> votedSpans,
        IReadOnlyList<SourceSpan> quoteSpans) =>
        quoteSpans.Select(quote =>
        {
            string? bestCharacter = null;
            int bestOverlap = 0;
            foreach (VotedSpan voted in votedSpans)
            {
                if (voted.Span.SpineIndex != quote.SpineIndex)
                {
                    continue;
                }

                int overlap = Math.Min(voted.Span.CharEnd, quote.CharEnd)
                    - Math.Max(voted.Span.CharStart, quote.CharStart);
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    bestCharacter = voted.Character?.CharacterId;
                }
            }

            return bestCharacter;
        }).ToArray();

    private static CharacterReview Character(string name, params SourceSpan[] spans) =>
        new(name, name, spans.Length, [], [], spans, [name],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>());
}
