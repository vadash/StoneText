using System.Security.Cryptography;
using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>One planned speech unit: the exact text the provider receives, its role, and the
/// chapter it came from. Index and id are the book-wide streaming order.</summary>
internal sealed record SynthesisChunk(int Index, string ChunkId, int SpineIndex, string Role, string Text, string TextSha256);

/// <summary>
/// Plans the lossless speech chunk stream of a conversion: included chapters in spine order,
/// narration and dialogue as ordered source-role segments that never cross a chapter, speaker,
/// or role boundary, and oversized segments split at a sentence, clause, or word boundary.
/// Whitespace-only narration emits no chunk, because there is nothing to speak.
/// </summary>
internal static class SynthesisChunkPlanner
{
    public const string NarratorRole = "narrator";

    public const string UnknownSpeakerRole = "unknown-speaker";

    public static IReadOnlyList<SynthesisChunk> Plan(
        IReadOnlyList<Chapter> includedChapters, AnalysisResult analysis, int chunkLimitCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkLimitCharacters, 1);
        IReadOnlyList<DialoguePassage> passages = analysis.DialoguePassages();
        var chunks = new List<SynthesisChunk>();
        foreach (Chapter chapter in includedChapters)
        {
            foreach (Segment segment in OrderedSegments(chapter, passages))
            {
                foreach (string text in Split(segment.Text, chunkLimitCharacters))
                {
                    int index = chunks.Count;
                    chunks.Add(new SynthesisChunk(
                        index,
                        ChunkId(index),
                        chapter.SpineIndex,
                        segment.Role,
                        text,
                        Sha256Hex(text)));
                }
            }
        }
        return chunks;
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
        foreach (DialoguePassage passage in chapterPassages)
        {
            ValidateSpan(chapter, passage.Span, cursor);
            Segment? narration = narrationFor(cursor, passage.Span.CharStart);
            if (narration is not null)
                yield return narration;
            Segment? dialogue = dialogueFor(passage);
            if (dialogue is not null)
                yield return dialogue;
            cursor = passage.Span.CharEnd;
        }

        Segment? trailing = narrationFor(cursor, chapter.Text.Length);
        if (trailing is not null)
            yield return trailing;

        Segment? narrationFor(int start, int end) =>
            end > start && !string.IsNullOrWhiteSpace(chapter.Text[start..end])
                ? new Segment(NarratorRole, chapter.Text[start..end])
                : null;

        Segment? dialogueFor(DialoguePassage passage)
        {
            string text = chapter.Text[passage.Span.CharStart..passage.Span.CharEnd];
            return text.Length == 0 ? null : new Segment(passage.CharacterId ?? UnknownSpeakerRole, text);
        }
    }

    private static void ValidateSpan(Chapter chapter, SourceSpan span, int cursor)
    {
        if (span.CharStart < 0 || span.CharEnd > chapter.Text.Length || span.CharStart > span.CharEnd)
        {
            throw new ConversionFailedException(
                ConversionStage.Chunking,
                $"A dialogue span [{span.CharStart}, {span.CharEnd}) lies outside chapter {chapter.SpinePosition} "
                + $"({chapter.SourceHref}), whose text is {chapter.Text.Length} characters.");
        }
        if (span.CharStart < cursor)
        {
            throw new ConversionFailedException(
                ConversionStage.Chunking,
                $"Dialogue spans overlap in chapter {chapter.SpinePosition} ({chapter.SourceHref}): "
                + $"a span starting at {span.CharStart} overlaps the span ending at {cursor}.");
        }
    }

    /// <summary>
    /// Splits one oversized segment at the last sentence-ending period inside the limit, else the
    /// last comma, else the last space, else the hard limit. The split keeps its separator. The
    /// limit counts Unicode scalar values, so a split never lands inside a surrogate pair.
    /// </summary>
    private static IEnumerable<string> Split(string text, int limit)
    {
        int start = 0;
        while (start < text.Length)
        {
            int remaining = ScalarCount(text.AsSpan(start));
            if (remaining <= limit)
            {
                yield return text[start..];
                yield break;
            }

            int boundary = Utf16OffsetAfterScalars(text, start, limit);
            int split = LastSeparatorBefore(text, start, boundary);
            yield return text[start..split];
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

    private static int ScalarCount(ReadOnlySpan<char> text)
    {
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
            count++;
        return count;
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

    private sealed record Segment(string Role, string Text);
}
