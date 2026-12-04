using System.Security.Cryptography;
using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Text;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// What the source says about the boundary after a chunk: a paragraph break, a sentence end, the
/// end of a chapter, or nothing a listener would notice. The last chunk of a chapter is always
/// <see cref="Chapter"/>, because the chapter boundary ends the stream with the chapter gap.
/// </summary>
public enum SeamClass
{
    None,
    Sentence,
    Paragraph,
    Chapter,
}

/// <summary>One planned speech unit: the exact source text, its role, the chapter it came from,
/// and the seam class of the boundary after it. The provider receives the text's speech form
/// (trailing punctuation trimmed) through <see cref="SpeechText.ForProvider"/>. Index and id are
/// the book-wide streaming order.</summary>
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
/// or role boundary, and oversized segments split at a sentence, clause, or word boundary.
/// A segment with no speakable character emits no chunk, because every provider normalizes such
/// text to nothing: BookNLP quote records that span only quotation marks never reach synthesis.
/// </summary>
internal static class SynthesisChunkPlanner
{
    public const string NarratorRole = "narrator";

    public const string UnknownSpeakerRole = "unknown-speaker";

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
        IReadOnlyList<Chapter> includedChapters, AnalysisResult analysis, int chunkLimitCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkLimitCharacters, 1);
        IReadOnlyList<DialoguePassage> passages = analysis.DialoguePassages();
        var chunks = new List<SynthesisChunk>();
        foreach (Chapter chapter in includedChapters)
        {
            IReadOnlyList<int> paragraphStarts = CalibreText.ParagraphStarts(chapter.Text);
            var planned = new List<Segment>();
            foreach (Segment segment in OrderedSegments(chapter, passages))
            {
                foreach ((int start, int end) in
                    Split(chapter.Text, segment.Start, segment.End, chunkLimitCharacters))
                {
                    // A split piece that is only punctuation has nothing to speak either.
                    if (IsSpeakable(chapter.Text[start..end]))
                        planned.Add(new Segment(segment.Role, start, end));
                }
            }

            for (int position = 0; position < planned.Count; position++)
            {
                int index = chunks.Count;
                Segment segment = planned[position];
                string text = chapter.Text[segment.Start..segment.End];
                SeamClass seam = position + 1 < planned.Count
                    ? ClassifySeam(paragraphStarts, segment.End, planned[position + 1].Start, text)
                    : SeamClass.Chapter;
                chunks.Add(new SynthesisChunk(
                    index,
                    ChunkId(index),
                    chapter.SpineIndex,
                    segment.Role,
                    text,
                    Sha256Hex(text),
                    seam));
            }
        }
        return chunks;
    }

    /// <summary>
    /// The seam after a chunk: a source paragraph break in the gap up to the next chunk's start
    /// wins over a sentence end; a comma, a space, or a split inside a clause reads as none.
    /// </summary>
    private static SeamClass ClassifySeam(
        IReadOnlyList<int> paragraphStarts, int previousEnd, int nextStart, string previousText)
    {
        foreach (int paragraphStart in paragraphStarts)
        {
            if (paragraphStart > nextStart)
                break;
            if (paragraphStart >= previousEnd)
                return SeamClass.Paragraph;
        }
        return EndsSentence(previousText) ? SeamClass.Sentence : SeamClass.None;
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

    private static IEnumerable<Segment> OrderedSegments(Chapter chapter, IReadOnlyList<DialoguePassage> passages)
    {
        List<DialoguePassage> chapterPassages = passages
            .Where(passage => passage.Span.SpineIndex == chapter.SpineIndex)
            .OrderBy(passage => passage.Span.CharStart)
            .ThenBy(passage => passage.Span.CharEnd)
            .ToList();

        int cursor = 0;
        int previousEnd = 0;
        foreach (DialoguePassage passage in chapterPassages)
        {
            ValidateSpan(chapter, passage.Span, previousEnd);
            Segment? narration = narrationFor(cursor, passage.Span.CharStart);
            if (narration is not null)
                yield return narration;
            cursor = passage.Span.CharStart;
            // A span of only quotation marks is a BookNLP record, not speech. It stays unspoken
            // and unconsumed, so the narration that follows keeps its characters instead of
            // losing them, and no provider ever receives text it would normalize to nothing.
            if (IsSpeakable(chapter.Text[passage.Span.CharStart..passage.Span.CharEnd]))
            {
                yield return new Segment(
                    passage.CharacterId ?? UnknownSpeakerRole,
                    passage.Span.CharStart,
                    passage.Span.CharEnd);
                cursor = passage.Span.CharEnd;
            }
            previousEnd = passage.Span.CharEnd;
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
    /// Splits one source span at the last sentence-ending period inside the limit, else the last
    /// comma, else the last space, else the hard limit, yielding offsets into <paramref name="text"/>.
    /// The split keeps its separator. The limit counts Unicode scalar values, so a split never
    /// lands inside a surrogate pair.
    /// </summary>
    private static IEnumerable<(int Start, int End)> Split(string text, int start, int end, int limit)
    {
        while (start < end)
        {
            int remaining = UnicodeText.ScalarCount(text.AsSpan(start, end - start));
            if (remaining <= limit)
            {
                yield return (start, end);
                yield break;
            }

            int boundary = Utf16OffsetAfterScalars(text, start, limit);
            int split = LastSeparatorBefore(text, start, boundary);
            yield return (start, split);
            start = split;
        }
    }

    private static int LastSeparatorBefore(string text, int start, int boundary)
    {
        foreach (char separator in "., ".AsSpan())
        {
            for (int index = boundary - 1; index >= start; index--)
            {
                if (text[index] == separator)
                    return index + 1;
            }
        }
        return boundary;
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
}
