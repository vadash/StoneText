using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>One final sentence with its chapter-local source span; a null key marks narration.</summary>
public sealed record KeyedSentence(string Text, SourceSpan Span, string? Key);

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
/// The chapter-aligned planner beside the old splitter path. It never packs two chapters into
/// one block, splits a chapter only over the hard cap, keys only sentences that overlap an
/// utterance span, and mints deterministic block keys. The old <see cref="SentenceSplitter"/>
/// packing and <see cref="SplitSentence.Assignable"/> path stay unchanged until the old assign
/// stage is removed.
/// </summary>
public static partial class ChapterBlockPlanner
{
    /// <summary>The token budget a long-chapter sub-block aims at.</summary>
    public const int TargetTokens = 4000;

    /// <summary>The token cap a chapter must exceed before it splits, and a sub-block never exceeds.</summary>
    public const int HardCapTokens = 6000;

    /// <summary>The number of previous chapter sentences sent as read-only overlap.</summary>
    public const int OverlapSentenceCount = 20;

    /// <summary>
    /// Plans the chapters in spine order. A chapter within the hard cap is exactly one block;
    /// a longer chapter splits into sequential sub-blocks that overlap inside the chapter only.
    /// The block sentence keys exclude the read-only overlap keys.
    /// </summary>
    public static IReadOnlyList<ChapterBlock> Plan(IReadOnlyList<Chapter> chapters)
    {
        List<ChapterBlock> blocks = [];
        int sentenceStartIndex = 0;
        int blockIndex = 0;
        foreach (Chapter chapter in chapters.OrderBy(chapter => chapter.SpineIndex))
        {
            IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);
            List<TextSpan> spans = UtteranceSpans(chapter.Text);
            bool[] keyed = sentences.Select(sentence => Intersects(sentence.Span, spans)).ToArray();

            int start = 0;
            while (start < sentences.Count)
            {
                int count = ChunkLength(sentences, start);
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
                        key);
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

    private static int ChunkLength(IReadOnlyList<SplitSentence> sentences, int start)
    {
        if (start == 0)
        {
            int chapterTokens = 0;
            for (int index = 0; index < sentences.Count; index++)
            {
                chapterTokens += SentenceSplitter.EstimateTokens(sentences[index].Text);
            }

            if (chapterTokens <= HardCapTokens)
            {
                return sentences.Count;
            }
        }

        int end = start;
        int tokens = 0;
        while (end < sentences.Count)
        {
            int sentenceTokens = SentenceSplitter.EstimateTokens(sentences[end].Text);
            if (tokens + sentenceTokens > TargetTokens && end > start)
            {
                break;
            }

            tokens += sentenceTokens;
            end++;
        }

        return end - start;
    }

    private static bool Intersects(SourceSpan sentence, List<TextSpan> spans)
    {
        foreach (TextSpan span in spans)
        {
            if (span.Start < sentence.CharEnd && span.End > sentence.CharStart)
            {
                return true;
            }
        }

        return false;
    }

    private static List<TextSpan> UtteranceSpans(string text)
    {
        List<TextSpan> spans = [];
        OpenSpan? quote = null;
        int lineStart = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (quote is { } carried && StartsWithQuoteOpener(line))
            {
                AddQuoted(spans, carried, lineStart);
                quote = null;
            }

            int bracket = -1;
            int angle = -1;
            bool italic = false;
            int italicStart = -1;
            for (int offset = 0; offset < rawLine.Length; offset++)
            {
                char character = rawLine[offset];
                int position = lineStart + offset;
                if (IsQuoteMarker(character))
                {
                    if (quote is { } openQuote)
                    {
                        AddQuoted(spans, openQuote, position + 1);
                        quote = null;
                    }
                    else
                    {
                        quote = new OpenSpan(position);
                    }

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

            lineStart += rawLine.Length + 1;
        }

        if (quote is { } trailingQuote)
        {
            AddQuoted(spans, trailingQuote, text.Length);
        }

        return spans;
    }

    private static bool StartsWithQuoteOpener(string line) =>
        line.Length > 0 && line[0] is '"' or '“' or '«' or '„' or '‘' or '‹';

    private static bool IsQuoteMarker(char character) =>
        character is '"' or '“' or '”' or '«' or '»' or '„' or '‘' or '‹' or '›';

    private static void AddQuoted(List<TextSpan> spans, OpenSpan open, int end) =>
        spans.Add(new TextSpan(open.Start, end));

    private static void AddConditional(List<TextSpan> spans, string text, int start, int end)
    {
        if (ContainsLetter(text, start, end))
        {
            spans.Add(new TextSpan(start, end));
        }
    }

    private static void AddItalic(List<TextSpan> spans, string text, string line, int start, int end)
    {
        if (FirstPersonPronoun().IsMatch(text.AsSpan(start, end - start)) || ThoughtVerb().IsMatch(line))
        {
            spans.Add(new TextSpan(start, end));
        }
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

    [GeneratedRegex(@"\b(?:I|me|my)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstPersonPronoun();

    [GeneratedRegex(
        @"\b(?:thought|wondered|mused|realized|knew|felt|думал|думала|подумал|подумала)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThoughtVerb();

    private readonly record struct OpenSpan(int Start);

    private readonly record struct TextSpan(int Start, int End);
}
