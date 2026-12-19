using System.Security.Cryptography;
using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Text;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// What the source says about the boundary after a chunk: a mid-sentence speaker change, a
/// paragraph break, a sentence end, the end of a chapter, a heading line, a scene break, or
/// nothing a listener would notice. The last chunk of a chapter is always <see cref="Chapter"/>,
/// because the chapter boundary ends the stream with the chapter gap. Sentence, paragraph,
/// heading, scene break, and chapter outrank a role switch; a scene break overrides lower sentence
/// and paragraph seams but never a heading seam, and the chapter seam always wins on the last
/// chunk.
/// </summary>
public enum SeamClass
{
    None,
    RoleSwitch,
    Sentence,
    Paragraph,
    Heading,
    SceneBreak,
    Chapter,
}

/// <summary>One planned speech unit: the exact source text, its role, the chapter it came from,
/// and the seam class of the boundary after it. The provider receives the text's cleaned,
/// normalized, lexicon-applied speech form through <see cref="SpeechText.ForProvider"/>. Index
/// and id are the book-wide streaming order.</summary>
internal sealed record SynthesisChunk(
    int Index,
    string ChunkId,
    int SpineIndex,
    string Role,
    string Text,
    string TextSha256,
    SeamClass Seam = SeamClass.None);

/// <summary>
/// Plans the lossless speech chunk stream of a conversion: included chapters in spine order,
/// narration and dialogue as ordered source-role segments that never cross a chapter, speaker,
/// or role boundary, a leading chapter heading as its own narration chunk, standalone divider
/// lines omitted with a scene break on the preceding speech and standalone silent punctuation
/// lines omitted without one, in narration and dialogue alike, and oversized segments split
/// at a paragraph, sentence, clause, or word boundary. Narrator runs also split at paragraph breaks once they
/// exceed a soft paragraph budget so providers receive consistent paragraph pauses. A segment
/// with no speakable character, or whose provider speech form is empty, emits no chunk, because
/// every provider normalizes such text to nothing: BookNLP quote records that span only
/// quotation marks and standalone link-only paragraphs never reach synthesis.
/// </summary>
internal static class SynthesisChunkPlanner
{
    public const string NarratorRole = "narrator";

    public const string UnknownSpeakerRole = "unknown-speaker";

    private const int SoftParagraphBudget = 550;

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr.",
        "mrs.",
        "ms.",
        "dr.",
        "prof.",
        "st.",
        "sr.",
        "jr.",
        "vs.",
        "etc.",
        "e.g.",
        "i.e.",
    };

    /// <summary>
    /// Whether a provider can speak the text: it carries at least one Unicode letter or digit.
    /// A chunk of quotation marks, dashes, symbols, or emoji normalizes to empty in ptts, and
    /// every compliant provider refuses it, so it must never enter a frozen chunk stream.
    /// </summary>
    public static bool IsSpeakable(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
                return true;
        }
        return false;
    }

    public static IReadOnlyList<SynthesisChunk> Plan(
        IReadOnlyList<Chapter> includedChapters,
        AnalysisResult analysis,
        int chunkLimitCharacters,
        IReadOnlyCollection<string>? providerIds = null,
        PronunciationLexicon? lexicon = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkLimitCharacters, 1);
        var measure = new ChunkMeasure(providerIds, lexicon);
        IReadOnlyList<DialoguePassage> passages = analysis.DialoguePassages();
        var chunks = new List<SynthesisChunk>();
        foreach (Chapter chapter in includedChapters)
        {
            string chapterText = chapter.Text;
            IReadOnlyList<int> paragraphStarts = CalibreText.ParagraphStarts(chapterText);
            var planned = new List<PlannedPiece>();
            int contentStart = AddHeading(chapter, chunkLimitCharacters, planned, measure);
            foreach (Segment segment in OrderedSegments(chapter, passages, contentStart))
            {
                AddSegment(
                    chapterText,
                    segment.Start,
                    segment.End,
                    segment.Role,
                    chunkLimitCharacters,
                    splitParagraphsByBudget: segment.Role == NarratorRole,
                    planned,
                    measure);
            }

            for (int position = 0; position < planned.Count; position++)
            {
                int index = chunks.Count;
                PlannedPiece piece = planned[position];
                string text = chapterText[piece.Start..piece.End];
                SeamClass seam = position + 1 == planned.Count
                    ? SeamClass.Chapter
                    : piece.ForcedSeam
                        ?? ClassifySeam(
                            paragraphStarts,
                            piece.End,
                            planned[position + 1].Start,
                            text,
                            piece.Role,
                            planned[position + 1].Role);
                chunks.Add(new SynthesisChunk(
                    index,
                    ChunkId(index),
                    chapter.SpineIndex,
                    piece.Role,
                    text,
                    Sha256Hex(text),
                    seam));
            }
        }
        return chunks;
    }

    private static int AddHeading(
        Chapter chapter, int limit, List<PlannedPiece> planned, ChunkMeasure measure)
    {
        string text = chapter.Text;
        int headingEnd = ChapterHeading.End(chapter);
        if (headingEnd == 0)
            return 0;

        int headingStart = 0;
        while (headingStart < headingEnd && char.IsWhiteSpace(text[headingStart]))
            headingStart++;

        int bodyStart = SkipWhitespace(text, headingEnd, text.Length);
        if (measure.IsSpeakable(text, headingStart, bodyStart))
        {
            int firstPiece = planned.Count;
            AddSegment(
                text,
                headingStart,
                bodyStart,
                NarratorRole,
                limit,
                splitParagraphsByBudget: false,
                planned,
                measure);
            if (planned.Count > firstPiece)
                planned[^1] = planned[^1] with { ForcedSeam = SeamClass.Heading };
        }
        return bodyStart;
    }

    private static void AddSegment(
        string text,
        int start,
        int end,
        string role,
        int limit,
        bool splitParagraphsByBudget,
        List<PlannedPiece> planned,
        ChunkMeasure measure)
    {
        int cursor = start;
        int lineStart = start;
        while (lineStart < end)
        {
            int newline = text.IndexOf('\n', lineStart, end - lineStart);
            int lineEnd = newline < 0 ? end : newline;
            int afterLine = newline < 0 ? end : newline + 1;
            bool standalone = IsLineStart(text, lineStart)
                && IsLineEnd(text, lineEnd)
                && !text.AsSpan(lineStart, lineEnd - lineStart).IsWhiteSpace();
            if (standalone)
            {
                LineKind kind = DividerClassifier.Classify(
                    text.AsSpan(lineStart, lineEnd - lineStart));
                if (kind != LineKind.Speech)
                {
                    int regionEnd = TrimEndWhitespace(text, cursor, lineStart);
                    if (regionEnd > cursor)
                    {
                        AddSplitPieces(
                            text,
                            cursor,
                            regionEnd,
                            role,
                            limit,
                            splitParagraphsByBudget,
                            planned,
                            measure);
                    }
                    if (kind == LineKind.SceneBreak)
                        MarkSceneBreak(planned);
                    cursor = SkipWhitespace(text, afterLine, end);
                    lineStart = cursor;
                    continue;
                }
            }
            lineStart = afterLine;
        }
        if (cursor < end)
        {
            AddSplitPieces(
                text,
                cursor,
                end,
                role,
                limit,
                splitParagraphsByBudget,
                planned,
                measure);
        }
    }

    private static void MarkSceneBreak(List<PlannedPiece> planned)
    {
        if (planned.Count == 0)
            return;
        PlannedPiece last = planned[^1];
        if (last.ForcedSeam is SeamClass.Heading or SeamClass.Chapter)
            return;
        planned[^1] = last with { ForcedSeam = SeamClass.SceneBreak };
    }

    private static void AddSplitPieces(
        string text,
        int start,
        int end,
        string role,
        int limit,
        bool splitParagraphsByBudget,
        List<PlannedPiece> planned,
        ChunkMeasure measure)
    {
        foreach ((int pieceStart, int pieceEnd) in
            Split(text, start, end, limit, splitParagraphsByBudget, measure))
        {
            if (measure.IsSpeakable(text, pieceStart, pieceEnd))
                planned.Add(new PlannedPiece(role, pieceStart, pieceEnd));
        }
    }

    private static bool IsLineStart(string text, int offset)
    {
        int index = offset - 1;
        while (index >= 0 && text[index] is ' ' or '\t')
            index--;
        return index < 0 || text[index] == '\n';
    }

    private static bool IsLineEnd(string text, int offset)
    {
        int index = offset;
        while (index < text.Length && text[index] is ' ' or '\t')
            index++;
        return index >= text.Length || text[index] == '\n';
    }

    private static int SkipWhitespace(string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        return start;
    }

    private static int TrimEndWhitespace(string text, int start, int end)
    {
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;
        return end;
    }

    /// <summary>
    /// The seam after a chunk: a source paragraph break in the gap up to the next chunk's start
    /// wins over a sentence end, which wins over a mid-sentence speaker change; a comma, a space,
    /// or a split inside a clause with the same speaker reads as none.
    /// </summary>
    private static SeamClass ClassifySeam(
        IReadOnlyList<int> paragraphStarts,
        int previousEnd,
        int nextStart,
        string previousText,
        string previousRole,
        string nextRole)
    {
        foreach (int paragraphStart in paragraphStarts)
        {
            if (paragraphStart > nextStart)
                break;
            if (paragraphStart >= previousEnd)
                return SeamClass.Paragraph;
        }
        if (EndsSentence(previousText))
            return SeamClass.Sentence;
        return string.Equals(previousRole, nextRole, StringComparison.Ordinal)
            ? SeamClass.None
            : SeamClass.RoleSwitch;
    }

    private static bool EndsSentence(string text)
    {
        int end = text.Length;
        while (end > 0)
        {
            char last = text[end - 1];
            if (!char.IsWhiteSpace(last)
                && last is not ('"' or '\'' or ')' or ']' or '}' or '”' or '’' or '»' or '›'))
            {
                break;
            }
            end--;
        }
        return end > 0 && text[end - 1] is '.' or '!' or '?' or '…';
    }

    public static string ChunkId(int index) => $"chunk-{index:D6}";

    private static IEnumerable<Segment> OrderedSegments(
        Chapter chapter, IReadOnlyList<DialoguePassage> passages, int contentStart)
    {
        List<DialoguePassage> chapterPassages = passages
            .Where(passage => passage.Span.SpineIndex == chapter.SpineIndex)
            .OrderBy(passage => passage.Span.CharStart)
            .ThenBy(passage => passage.Span.CharEnd)
            .ToList();

        int cursor = contentStart;
        int previousEnd = 0;
        foreach (DialoguePassage passage in chapterPassages)
        {
            ValidateSpan(chapter, passage.Span, previousEnd);
            previousEnd = passage.Span.CharEnd;
            if (passage.Span.CharEnd <= contentStart)
                continue;
            int passageStart = Math.Max(passage.Span.CharStart, contentStart);
            int passageEnd = passage.Span.CharEnd;
            Segment? narration = narrationFor(cursor, passageStart);
            if (narration is not null)
                yield return narration;
            cursor = passageStart;
            // A span of only quotation marks is a BookNLP record, not speech. It stays unspoken
            // and unconsumed, so the narration that follows keeps its characters instead of
            // losing them, and no provider ever receives text it would normalize to nothing.
            if (IsSpeakable(chapter.Text[passageStart..passageEnd]))
            {
                yield return new Segment(
                    passage.CharacterId ?? UnknownSpeakerRole,
                    passageStart,
                    passageEnd);
                cursor = passageEnd;
            }
        }

        Segment? trailing = narrationFor(cursor, chapter.Text.Length);
        if (trailing is not null)
            yield return trailing;

        Segment? narrationFor(int start, int end) =>
            end > start && IsSpeakable(chapter.Text[start..end])
                ? new Segment(NarratorRole, start, end)
                : null;
    }

    private static void ValidateSpan(Chapter chapter, SourceSpan span, int previousEnd)
    {
        if (span.CharStart < 0 || span.CharEnd > chapter.Text.Length || span.CharStart > span.CharEnd)
        {
            throw new ConversionFailedException(
                ConversionStage.Chunking,
                $"A dialogue span [{span.CharStart}, {span.CharEnd}) lies outside chapter {chapter.SpinePosition} "
                + $"({chapter.Title ?? "untitled"}), whose text is {chapter.Text.Length} characters.");
        }
        if (span.CharStart < previousEnd)
        {
            throw new ConversionFailedException(
                ConversionStage.Chunking,
                $"Dialogue spans overlap in chapter {chapter.SpinePosition} ({chapter.Title ?? "untitled"}): "
                + $"a span starting at {span.CharStart} overlaps the span ending at {previousEnd}.");
        }
    }

    /// <summary>
    /// Splits one source span at the last paragraph break, sentence end, clause separator, or
    /// whitespace inside the provider limit, else at the hard limit, yielding offsets into
    /// <paramref name="text"/>. The split keeps its separator. The budget is the larger of the
    /// source Unicode scalar count and the provider speech form's scalar count across every
    /// participating provider, so an expanded chunk still splits, and a single scalar whose
    /// expansion cannot fit still advances so the loop terminates.
    /// </summary>
    private static IEnumerable<(int Start, int End)> Split(
        string text,
        int start,
        int end,
        int limit,
        bool splitParagraphsByBudget,
        ChunkMeasure measure)
    {
        while (start < end)
        {
            int remaining = UnicodeText.ScalarCount(text.AsSpan(start, end - start));
            int limitEnd = remaining <= limit
                ? end
                : Utf16OffsetAfterScalars(text, start, limit);
            if (splitParagraphsByBudget && remaining > SoftParagraphBudget)
            {
                int paragraphSplit = SoftParagraphSplit(text, start, end);
                if (paragraphSplit > start
                    && paragraphSplit < end
                    && paragraphSplit <= limitEnd
                    && measure.Fits(text, start, paragraphSplit, limit))
                {
                    yield return (start, paragraphSplit);
                    start = paragraphSplit;
                    continue;
                }
            }
            if (remaining <= limit && measure.Fits(text, start, end, limit))
            {
                yield return (start, end);
                yield break;
            }

            int fittingEnd = LargestFittingEnd(text, start, limitEnd, limit, measure);
            int split = SplitBoundary(text, start, fittingEnd);
            if (split <= start || !measure.Fits(text, start, split, limit))
                split = fittingEnd > start ? fittingEnd : AdvanceOneScalar(text, start, end);
            yield return (start, split);
            start = split;
        }
    }

    private static int LargestFittingEnd(
        string text, int start, int upperBound, int limit, ChunkMeasure measure)
    {
        int maxScalars = UnicodeText.ScalarCount(text.AsSpan(start, upperBound - start));
        int low = 0;
        int high = maxScalars;
        while (low < high)
        {
            int middle = low + ((high - low + 1) / 2);
            int candidate = Utf16OffsetAfterScalars(text, start, middle);
            if (measure.Fits(text, start, candidate, limit))
                low = middle;
            else
                high = middle - 1;
        }
        return Utf16OffsetAfterScalars(text, start, low);
    }

    private static int AdvanceOneScalar(string text, int start, int end)
    {
        foreach (Rune rune in text.AsSpan(start, end - start).EnumerateRunes())
            return start + rune.Utf16SequenceLength;
        return end;
    }

    private static int SoftParagraphSplit(string text, int start, int end)
    {
        int softBoundary = Utf16OffsetAfterScalars(text, start, SoftParagraphBudget);
        int chosen = -1;
        int first = -1;
        foreach (int breakEnd in ParagraphBreakEnds(text, start, end))
        {
            if (breakEnd >= end)
                continue;
            if (first < 0)
                first = breakEnd;
            if (breakEnd <= softBoundary)
            {
                chosen = breakEnd;
                continue;
            }
            break;
        }
        return chosen > 0 ? chosen : first;
    }

    private static int SplitBoundary(string text, int start, int boundary)
    {
        int split = LastParagraphBreakEnd(text, start, boundary);
        if (split > start)
            return split;

        split = LastSentenceBoundary(text, start, boundary);
        if (split > start)
            return split;

        split = LastClauseBoundary(text, start, boundary);
        if (split > start)
            return split;

        split = LastWhitespaceBoundary(text, start, boundary);
        if (split > start)
            return split;

        return boundary;
    }

    private static int LastParagraphBreakEnd(string text, int start, int boundary)
    {
        int last = start;
        foreach (int breakEnd in ParagraphBreakEnds(text, start, boundary))
            last = breakEnd;
        return last;
    }

    private static IEnumerable<int> ParagraphBreakEnds(string text, int start, int end)
    {
        int index = start;
        while (index + 1 < end)
        {
            if (text[index] == '\n' && text[index + 1] == '\n')
            {
                int breakEnd = index + 2;
                while (breakEnd < end && text[breakEnd] == '\n')
                    breakEnd++;
                yield return breakEnd;
                index = breakEnd;
                continue;
            }
            index++;
        }
    }

    private static int LastSentenceBoundary(string text, int start, int boundary)
    {
        for (int index = boundary - 1; index >= start; index--)
        {
            char current = text[index];
            if (current is not ('.' or '!' or '?' or '…'))
                continue;
            if (current == '.' && IsNonBoundaryPeriod(text, start, index))
                continue;
            int end = index + 1;
            while (end < boundary
                && (IsTerminalPunctuation(text[end]) || IsClosingDelimiter(text[end])))
            {
                end++;
            }
            return end;
        }
        return start;
    }

    private static bool IsNonBoundaryPeriod(string text, int start, int index)
    {
        if (index > start
            && index + 1 < text.Length
            && char.IsDigit(text[index - 1])
            && char.IsDigit(text[index + 1]))
        {
            return true;
        }

        int wordStart = index;
        while (wordStart > start
            && (char.IsLetter(text[wordStart - 1]) || text[wordStart - 1] == '.'))
        {
            wordStart--;
        }
        string token = text[wordStart..(index + 1)];
        if (Abbreviations.Contains(token))
            return true;

        string stem = text[wordStart..index];
        if (stem.Length == 1 && char.IsLetter(stem[0]))
            return true;

        if (stem.Length >= 3 && stem.Contains('.'))
        {
            bool initials = true;
            foreach (string part in stem.Split('.'))
            {
                if (part.Length != 1 || !char.IsLetter(part[0]))
                {
                    initials = false;
                    break;
                }
            }
            if (initials)
                return true;
        }
        return false;
    }

    private static bool IsTerminalPunctuation(char value) =>
        value is '.' or '!' or '?' or '…';

    private static bool IsClosingDelimiter(char value) =>
        value is '"' or '\'' or ')' or ']' or '}' or '”' or '’' or '»' or '›';

    private static int LastClauseBoundary(string text, int start, int boundary)
    {
        for (int index = boundary - 1; index >= start; index--)
        {
            if (text[index] is ';' or ':' or '—' or ',')
                return index + 1;
        }
        return start;
    }

    private static int LastWhitespaceBoundary(string text, int start, int boundary)
    {
        for (int index = boundary - 1; index >= start; index--)
        {
            if (char.IsWhiteSpace(text[index]))
                return index + 1;
        }
        return start;
    }

    private static int Utf16OffsetAfterScalars(string text, int start, int scalarCount)
    {
        int offset = start;
        int remaining = scalarCount;
        foreach (Rune rune in text.AsSpan(start).EnumerateRunes())
        {
            if (remaining == 0)
                break;
            offset += rune.Utf16SequenceLength;
            remaining--;
        }
        return offset;
    }

    private static string Sha256Hex(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private sealed record Segment(string Role, int Start, int End);

    private sealed record PlannedPiece(
        string Role, int Start, int End, SeamClass? ForcedSeam = null);

    private sealed class ChunkMeasure(
        IReadOnlyCollection<string>? providerIds,
        PronunciationLexicon? lexicon)
    {
        public bool Fits(string text, int start, int end, int limit) =>
            EffectiveScalarCount(text, start, end) <= limit;

        // Raw source letters are not enough: a link-only slice carries letters yet its speech
        // form is empty, and an empty speech form crashes compliant providers.
        public bool IsSpeakable(string text, int start, int end)
        {
            string slice = text[start..end];
            if (!SynthesisChunkPlanner.IsSpeakable(slice))
                return false;
            if (!SynthesisChunkPlanner.IsSpeakable(SpeechText.ForProvider(slice, null, lexicon)))
                return false;
            if (providerIds is not null)
            {
                foreach (string providerId in providerIds)
                {
                    if (!SynthesisChunkPlanner.IsSpeakable(
                            SpeechText.ForProvider(slice, providerId, lexicon)))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private int EffectiveScalarCount(string text, int start, int end)
        {
            int source = UnicodeText.ScalarCount(text.AsSpan(start, end - start));
            return Math.Max(source, ExpandedScalarCount(text[start..end]));
        }

        private int ExpandedScalarCount(string slice)
        {
            if (providerIds is null || providerIds.Count == 0)
                return UnicodeText.ScalarCount(SpeechText.ForProvider(slice, null, lexicon).AsSpan());

            int worst = 0;
            foreach (string providerId in providerIds)
            {
                int count = UnicodeText.ScalarCount(
                    SpeechText.ForProvider(slice, providerId, lexicon).AsSpan());
                if (count > worst)
                    worst = count;
            }
            return worst;
        }
    }
}
