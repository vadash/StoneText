using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>One online span and the character that won its vote, or null for narration.</summary>
public sealed record VotedSpan(SourceSpan Span, CharacterReview? Character);

/// <summary>
/// Deterministic narration cleanup over voted spans: scissors move long non-dialogue character
/// spans to narration, then one sandwich pass attributes narration between the same character.
/// </summary>
public static class SpanSurgery
{
    private const int ScissorsMinimumCharacters = 100;

    /// <summary>
    /// Returns a sorted copy in chapter, start, end, then character-identity order without
    /// changing the input. Scissors run first so a cut flank cannot absorb its neighbour;
    /// the sandwich pass never revisits an earlier span.
    /// </summary>
    public static IReadOnlyList<VotedSpan> Apply(
        IReadOnlyList<VotedSpan> votedSpans,
        IReadOnlyList<SourceSpan> offlineQuoteSpans)
    {
        ArgumentNullException.ThrowIfNull(votedSpans);
        ArgumentNullException.ThrowIfNull(offlineQuoteSpans);
        List<VotedSpan> spans = [.. votedSpans];
        spans.Sort(CompareSpans);

        for (int index = 0; index < spans.Count; index++)
        {
            VotedSpan voted = spans[index];
            if (voted.Character is not null
                && !OverlapsQuote(voted.Span, offlineQuoteSpans)
                && voted.Span.CharEnd - voted.Span.CharStart >= ScissorsMinimumCharacters)
            {
                spans[index] = voted with { Character = null };
            }
        }

        for (int index = 1; index < spans.Count - 1; index++)
        {
            VotedSpan middle = spans[index];
            if (middle.Character is not null)
            {
                continue;
            }

            VotedSpan left = spans[index - 1];
            VotedSpan right = spans[index + 1];
            // Stricter than the probe: quote-overlapping middles keep their vote so surgery
            // never changes who a quote is attributed to.
            if (left.Character is null
                || right.Character is null
                || !string.Equals(left.Character.CharacterId, right.Character.CharacterId, StringComparison.Ordinal)
                || left.Span.SpineIndex != middle.Span.SpineIndex
                || middle.Span.SpineIndex != right.Span.SpineIndex
                || OverlapsQuote(middle.Span, offlineQuoteSpans))
            {
                continue;
            }

            spans[index] = middle with { Character = left.Character };
        }

        return spans;
    }

    private static int CompareSpans(VotedSpan left, VotedSpan right)
    {
        int chapter = left.Span.SpineIndex.CompareTo(right.Span.SpineIndex);
        if (chapter != 0)
        {
            return chapter;
        }

        int start = left.Span.CharStart.CompareTo(right.Span.CharStart);
        if (start != 0)
        {
            return start;
        }

        int end = left.Span.CharEnd.CompareTo(right.Span.CharEnd);
        if (end != 0)
        {
            return end;
        }

        int unknownOrder = (left.Character is null ? 1 : 0).CompareTo(right.Character is null ? 1 : 0);
        return unknownOrder != 0
            ? unknownOrder
            : string.CompareOrdinal(left.Character?.CharacterId, right.Character?.CharacterId);
    }

    private static bool OverlapsQuote(SourceSpan span, IReadOnlyList<SourceSpan> quoteSpans)
    {
        foreach (SourceSpan quote in quoteSpans)
        {
            if (quote.SpineIndex == span.SpineIndex
                && quote.CharStart < span.CharEnd
                && quote.CharEnd > span.CharStart)
            {
                return true;
            }
        }

        return false;
    }
}
