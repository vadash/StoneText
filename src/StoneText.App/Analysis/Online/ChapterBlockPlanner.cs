using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>One final sentence with its chapter-local source span; a null key marks narration.</summary>
public sealed record KeyedSentence(string Text, SourceSpan Span, string? Key)
{
    private readonly IReadOnlyList<SourceSpan>? _utteranceSpans;

    /// <summary>The outer utterance spans clipped to this sentence, or the whole sentence span when none overlap it.</summary>
    public IReadOnlyList<SourceSpan> UtteranceSpans
    {
        get => _utteranceSpans is { Count: > 0 } ? _utteranceSpans : [Span];
        init => _utteranceSpans = value;
    }
}

/// <summary>
/// One chapter-aligned block: the keyed and narration sentences, the book-wide index of the
/// first sentence, and the read-only text overlap from the previous sub-block.
/// </summary>
public sealed record ChapterBlock(
    int BlockIndex,
    int SpineIndex,
    IReadOnlyList<KeyedSentence> Sentences,
    int SentenceStartIndex,
    IReadOnlyList<string> OverlapSentences);

/// <summary>
/// Plans chapter-aligned blocks for online analysis. It never packs two chapters into one
/// block, splits a chapter only over the token or keyed-line hard cap, keys only sentences
/// that overlap an utterance span, and mints deterministic block keys.
/// </summary>
public static partial class ChapterBlockPlanner
{
    /// <summary>The token budget a long-chapter sub-block aims at.</summary>
    public const int TargetTokens = 4000;

    /// <summary>The token cap a chapter must exceed before it splits, and a sub-block never exceeds.</summary>
    public const int HardCapTokens = 6000;

    /// <summary>Conservative Stage 1 prompt overhead reserved outside block sentences.</summary>
    public const int PromptOverheadTokens = 2500;

    /// <summary>The keyed-line budget a long-chapter sub-block aims at.</summary>
    public const int TargetKeyedLines = 40;

    /// <summary>The keyed-line cap a chapter must exceed before it splits.</summary>
    public const int HardCapKeyedLines = 55;

    /// <summary>The number of previous chapter sentences sent as read-only overlap.</summary>
    public const int OverlapSentenceCount = 20;

    /// <summary>
    /// Plans the chapters in spine order. A chapter within the hard cap is exactly one block;
    /// a longer chapter splits into sequential sub-blocks that overlap inside the chapter only.
    /// The block sentence keys exclude the read-only overlap keys.
    /// </summary>
    public static IReadOnlyList<ChapterBlock> Plan(IReadOnlyList<Chapter> chapters) =>
        Plan(chapters, int.MaxValue);

    /// <summary>
    /// Plans blocks under an entry input-token ceiling: the fixed prompt overhead is reserved first,
    /// then the remaining budget bounds the target and hard token caps while keyed-line caps stay fixed.
    /// </summary>
    public static IReadOnlyList<ChapterBlock> Plan(IReadOnlyList<Chapter> chapters, int maxInputTokens)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        int budget = maxInputTokens > PromptOverheadTokens ? maxInputTokens - PromptOverheadTokens : 0;
        int hardCap = Math.Max(1, Math.Min(HardCapTokens, budget));
        int targetCap = Math.Max(1, Math.Min(TargetTokens, (int)((long)budget * 2 / 3)));
        List<ChapterBlock> blocks = [];
        int sentenceStartIndex = 0;
        int blockIndex = 0;
        foreach (Chapter chapter in chapters.OrderBy(chapter => chapter.SpineIndex))
        {
            IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);
            int headingEnd = ChapterHeading.End(chapter);
            List<TextSpan> spans = UtteranceSpans(MaskHeading(chapter.Text, headingEnd));
            SourceSpan[][] utteranceSpans = new SourceSpan[sentences.Count][];
            bool[] keyed = new bool[sentences.Count];
            for (int index = 0; index < sentences.Count; index++)
            {
                SplitSentence sentence = sentences[index];
                utteranceSpans[index] = ClippedUtteranceSpans(sentence.Span, spans, chapter.SpineIndex);
                keyed[index] = sentence.Span.CharEnd > headingEnd && utteranceSpans[index].Length > 0;
            }

            int start = 0;
            while (start < sentences.Count)
            {
                int count = ChunkLength(sentences, keyed, start, targetCap, hardCap);
                IReadOnlyList<string> overlap = start == 0
                    ? []
                    : sentences
                        .Skip(Math.Max(0, start - OverlapSentenceCount))
                        .Take(Math.Min(OverlapSentenceCount, start))
                        .Select(sentence => sentence.Text)
                        .ToArray();
                int keyedCount = 0;
                for (int index = start; index < start + count; index++)
                {
                    if (keyed[index])
                    {
                        keyedCount++;
                    }
                }

                IReadOnlyList<string> keys = PromptTopology.BuildSentenceKeys(blockIndex, keyedCount, overlap);
                KeyedSentence[] blockSentences = new KeyedSentence[count];
                int keyIndex = 0;
                for (int index = 0; index < count; index++)
                {
                    SplitSentence sentence = sentences[start + index];
                    string? key = keyed[start + index] ? keys[keyIndex++] : null;
                    blockSentences[index] = new KeyedSentence(
                        sentence.Text,
                        sentence.Span with { SpineIndex = chapter.SpineIndex },
                        key)
                    {
                        UtteranceSpans = utteranceSpans[start + index],
                    };
                }

                blocks.Add(new ChapterBlock(
                    blockIndex,
                    chapter.SpineIndex,
                    blockSentences,
                    sentenceStartIndex + start,
                    overlap));
                start += count;
                blockIndex++;
            }

            sentenceStartIndex += sentences.Count;
        }

        return blocks;
    }

    private static int ChunkLength(
        IReadOnlyList<SplitSentence> sentences,
        bool[] keyed,
        int start,
        int targetTokens,
        int hardCapTokens)
    {
        if (start == 0)
        {
            int chapterTokens = 0;
            int chapterKeyedLines = 0;
            for (int index = 0; index < sentences.Count; index++)
            {
                chapterTokens += SentenceSplitter.EstimateTokens(sentences[index].Text);
                if (keyed[index])
                {
                    chapterKeyedLines++;
                }
            }

            if (chapterTokens <= hardCapTokens && chapterKeyedLines <= HardCapKeyedLines)
            {
                return sentences.Count;
            }
        }

        int end = start;
        int tokens = 0;
        int keyedLines = 0;
        while (end < sentences.Count)
        {
            int sentenceTokens = SentenceSplitter.EstimateTokens(sentences[end].Text);
            int nextKeyedLines = keyedLines + (keyed[end] ? 1 : 0);
            if (end > start
                && (tokens + sentenceTokens > targetTokens || nextKeyedLines > TargetKeyedLines))
            {
                break;
            }

            tokens += sentenceTokens;
            keyedLines = nextKeyedLines;
            end++;
        }

        return end - start;
    }

    private static SourceSpan[] ClippedUtteranceSpans(
        SourceSpan sentence,
        IReadOnlyList<TextSpan> spans,
        int spineIndex)
    {
        List<TextSpan> clipped = [];
        foreach (TextSpan span in spans)
        {
            int start = Math.Max(sentence.CharStart, span.Start);
            int end = Math.Min(sentence.CharEnd, span.End);
            if (start < end)
            {
                clipped.Add(new TextSpan(start, end));
            }
        }

        if (clipped.Count == 0)
        {
            return [];
        }

        clipped.Sort((left, right) =>
            left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.End.CompareTo(right.End));
        List<SourceSpan> merged = [];
        int currentStart = clipped[0].Start;
        int currentEnd = clipped[0].End;
        for (int index = 1; index < clipped.Count; index++)
        {
            if (clipped[index].Start <= currentEnd)
            {
                currentEnd = Math.Max(currentEnd, clipped[index].End);
            }
            else
            {
                merged.Add(new SourceSpan(spineIndex, currentStart, currentEnd));
                currentStart = clipped[index].Start;
                currentEnd = clipped[index].End;
            }
        }

        merged.Add(new SourceSpan(spineIndex, currentStart, currentEnd));
        return [.. merged];
    }

    /// <summary>Blanks the heading region so no quote, bracket, or italic mark inside a
    /// chapter title opens a span or leaks quote state into paragraph one.</summary>
    private static string MaskHeading(string text, int headingEnd) =>
        headingEnd <= 0 ? text : new string(' ', headingEnd) + text[headingEnd..];

    private static List<TextSpan> UtteranceSpans(string text)
    {
        List<TextSpan> spans = [];
        List<OpenQuote> quotes = [];
        int lineStart = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            int bracket = -1;
            int angle = -1;
            bool italic = false;
            int italicStart = -1;
            for (int offset = 0; offset < rawLine.Length; offset++)
            {
                char character = rawLine[offset];
                int position = lineStart + offset;
                if (HandleQuote(character, position, text, spans, quotes))
                {
                    continue;
                }

                switch (character)
                {
                    case '[':
                        if (bracket < 0)
                        {
                            bracket = position;
                        }

                        break;
                    case ']':
                        if (bracket >= 0)
                        {
                            AddConditional(spans, text, bracket, position + 1);
                            bracket = -1;
                        }

                        break;
                    case '<':
                        if (angle < 0)
                        {
                            angle = position;
                        }

                        break;
                    case '>':
                        if (angle >= 0)
                        {
                            AddConditional(spans, text, angle, position + 1);
                            angle = -1;
                        }

                        break;
                    case '*':
                        int run = 1;
                        while (offset + run < rawLine.Length && rawLine[offset + run] == '*')
                        {
                            run++;
                        }

                        if (run == 1)
                        {
                            if (italic)
                            {
                                AddItalic(spans, text, line, italicStart, position + 1);
                                italic = false;
                            }
                            else
                            {
                                italic = true;
                                italicStart = position;
                            }
                        }

                        offset += run - 1;
                        break;
                }
            }

            CloseUnnestedSingleQuotes(spans, quotes, lineStart + rawLine.Length);
            CloseAll(spans, quotes, lineStart + rawLine.Length);
            lineStart += rawLine.Length + 1;
        }

        return spans;
    }

    private static bool HandleQuote(
        char character,
        int position,
        string text,
        List<TextSpan> spans,
        List<OpenQuote> quotes)
    {
        switch (character)
        {
            case '"':
                // A straight mark either closes the innermost open double quote or opens
                // a nested one. Converted books mix shapes (“...world"), so closing must
                // cover every double kind; a stray closer after a letter is a closer, not
                // a new quote, or the state swallows the narration after it.
                if (QuoteTypography.IsInchMark(text, position))
                {
                    // A digit-led mark (5'2", 12") is a measurement, never a closer.
                    return true;
                }

                if (QuoteTypography.CanOpenStraightQuote(text, position))
                {
                    quotes.Add(new OpenQuote(QuoteKind.Straight, position));
                    return true;
                }

                CloseInnermostDoubleQuote(position, spans, quotes);
                return true;
            case '“':
                if (!CloseQuote(QuoteKind.GermanDouble, position, spans, quotes))
                {
                    quotes.Add(new OpenQuote(QuoteKind.CurlyDouble, position));
                }

                return true;
            case '”':
                if (!CloseQuote(QuoteKind.CurlyDouble, position, spans, quotes))
                {
                    CloseInnermostDoubleQuote(position, spans, quotes);
                }

                return true;
            case '„':
                quotes.Add(new OpenQuote(QuoteKind.GermanDouble, position));
                return true;
            case '«':
                quotes.Add(new OpenQuote(QuoteKind.Guillemet, position));
                return true;
            case '»':
                CloseQuote(QuoteKind.Guillemet, position, spans, quotes);
                return true;
            case '‘':
                // A left single inside open single quotes closes them unless it sits at a
                // typographic opener (‘...‘ scare quotes share one shape for both marks),
                // so ‘Elsa Nightingale‘ ends where it started instead of keying the rest
                // of the paragraph. ‘Twas-style elisions still open at a boundary.
                if (HasOpenQuote(quotes, QuoteKind.Single)
                    && !QuoteTypography.CanOpenStraightQuote(text, position))
                {
                    CloseQuote(QuoteKind.Single, position, spans, quotes);
                }
                else if (!HasOpenQuote(quotes, QuoteKind.Single)
                    && !QuoteTypography.IsYearElision(text, position))
                {
                    quotes.Add(new OpenQuote(QuoteKind.Single, position));
                }

                // Otherwise a decade/year elision (‘90s, ‘76): consume it without opening.

                return true;
            case '’':
                if (!IsIntraWordApostrophe(text, position))
                {
                    CloseQuote(QuoteKind.Single, position, spans, quotes);
                }

                return true;
            case '‹':
                quotes.Add(new OpenQuote(QuoteKind.Single, position));
                return true;
            case '›':
                CloseQuote(QuoteKind.Single, position, spans, quotes);
                return true;
            default:
                return false;
        }
    }

    private static bool CloseQuote(
        QuoteKind kind,
        int position,
        List<TextSpan> spans,
        List<OpenQuote> quotes)
    {
        for (int index = quotes.Count - 1; index >= 0; index--)
        {
            if (quotes[index].Kind != kind)
            {
                continue;
            }

            for (int nested = quotes.Count - 1; nested >= index; nested--)
            {
                spans.Add(new TextSpan(quotes[nested].Start, position + 1));
            }

            quotes.RemoveRange(index, quotes.Count - index);
            return true;
        }

        return false;
    }

    /// <summary>Closes the innermost open double quote of any shape (straight, curly,
    /// German, guillemet); a mixed mark like ” or " ends whichever double precedes it.</summary>
    private static void CloseInnermostDoubleQuote(
        int position,
        List<TextSpan> spans,
        List<OpenQuote> quotes)
    {
        for (int index = quotes.Count - 1; index >= 0; index--)
        {
            if (IsDoubleKind(quotes[index].Kind))
            {
                CloseQuote(quotes[index].Kind, position, spans, quotes);
                return;
            }
        }
    }

    private static bool IsDoubleKind(QuoteKind kind) =>
        kind is QuoteKind.Straight or QuoteKind.CurlyDouble or QuoteKind.GermanDouble or QuoteKind.Guillemet;

    private static bool HasOpenQuote(List<OpenQuote> quotes, QuoteKind kind)
    {
        foreach (OpenQuote quote in quotes)
        {
            if (quote.Kind == kind)
            {
                return true;
            }
        }

        return false;
    }

    private static void CloseAll(List<TextSpan> spans, List<OpenQuote> quotes, int end)
    {
        foreach (OpenQuote quote in quotes)
        {
            spans.Add(new TextSpan(quote.Start, end));
        }

        quotes.Clear();
    }

    /// <summary>
    /// Ends an unclosed single quote at the paragraph break unless it is nested inside an outer
    /// double quote. This keys a single-quoted sentence that ends on its own line without letting
    /// a leading elision such as ‘Twas bleed into the following narration paragraphs.
    /// </summary>
    private static void CloseUnnestedSingleQuotes(List<TextSpan> spans, List<OpenQuote> quotes, int end)
    {
        int firstDouble = -1;
        for (int index = 0; index < quotes.Count; index++)
        {
            if (quotes[index].Kind != QuoteKind.Single)
            {
                firstDouble = index;
                break;
            }
        }

        int firstUnnested = -1;
        for (int index = 0; index < quotes.Count; index++)
        {
            if (quotes[index].Kind == QuoteKind.Single
                && (firstDouble < 0 || index < firstDouble))
            {
                firstUnnested = index;
                break;
            }
        }

        if (firstUnnested < 0)
        {
            return;
        }

        for (int index = firstUnnested; index < quotes.Count; index++)
        {
            spans.Add(new TextSpan(quotes[index].Start, end));
        }

        quotes.RemoveRange(firstUnnested, quotes.Count - firstUnnested);
    }

    private static bool IsIntraWordApostrophe(string text, int position) =>
        position > 0
        && position + 1 < text.Length
        && char.IsLetterOrDigit(text[position - 1])
        && char.IsLetterOrDigit(text[position + 1]);

    private static void AddConditional(List<TextSpan> spans, string text, int start, int end)
    {
        if (ContainsLetter(text, start, end))
        {
            spans.Add(new TextSpan(start, end));
        }
    }

    private static void AddItalic(List<TextSpan> spans, string text, string line, int start, int end)
    {
        if (FirstPersonPronoun().IsMatch(text.AsSpan(start, end - start))
            || ThoughtVerb().IsMatch(line)
            || IsStandaloneItalic(text, start, end))
        {
            spans.Add(new TextSpan(start, end));
        }
    }

    // A standalone italic span is keyed for Stage 1 to judge: it covers at least 70% of its
    // sentence, or its inner text ends a sentence. Short mid-sentence emphasis stays unkeyed.
    private static bool IsStandaloneItalic(string text, int start, int end)
    {
        ReadOnlySpan<char> inner = text.AsSpan(start + 1, Math.Max(0, end - start - 2));
        int last = inner.Length - 1;
        while (last >= 0 && char.IsWhiteSpace(inner[last]))
        {
            last--;
        }

        if (last >= 0 && inner[last] is '.' or '!' or '?' or '…')
        {
            return true;
        }

        int sentenceStart = start;
        while (sentenceStart > 0 && text[sentenceStart - 1] is not ('.' or '!' or '?' or '…' or '\n'))
        {
            sentenceStart--;
        }

        while (sentenceStart < start
            && (char.IsWhiteSpace(text[sentenceStart]) || text[sentenceStart] is '"' or '”' or '’' or ')' or ']'))
        {
            sentenceStart++;
        }

        int sentenceEnd = end;
        while (sentenceEnd < text.Length && text[sentenceEnd] is not ('.' or '!' or '?' or '…' or '\n'))
        {
            sentenceEnd++;
        }

        if (sentenceEnd < text.Length && text[sentenceEnd] is '.' or '!' or '?' or '…')
        {
            sentenceEnd++;
        }

        int sentenceLength = sentenceEnd - sentenceStart;
        if (sentenceStart == start)
        {
            sentenceLength--;
        }

        if (sentenceEnd == end)
        {
            sentenceLength--;
        }

        return sentenceLength > 0 && inner.Length * 10 >= sentenceLength * 7;
    }

    private static bool ContainsLetter(string text, int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            if (char.IsLetter(text[index]))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\b(?:(?-i:I)|me|my)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstPersonPronoun();

    [GeneratedRegex(
        @"\b(?:thought|wondered|mused|realized|knew|felt|думал|думала|подумал|подумала)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThoughtVerb();

    private enum QuoteKind
    {
        Straight,
        CurlyDouble,
        GermanDouble,
        Guillemet,
        Single,
    }

    private readonly record struct OpenQuote(QuoteKind Kind, int Start);

    private readonly record struct TextSpan(int Start, int End);
}
