using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.VoiceFix;

/// <summary>
/// One planned fix-up block: a contiguous run of a chapter's segments, its rendered user block,
/// and the previous block's trailing segments that ride along as read-only overlap context.
/// <see cref="CharacterCount"/> measures the user block's own passages and context line, never
/// the overlap lines.
/// </summary>
internal sealed record VoiceFixPlannedBlock(
    Chapter Chapter,
    int ChapterBlockIndex,
    VoiceFixUserBlock UserBlock,
    int Start,
    int End,
    int CharacterCount,
    IReadOnlyList<VoiceFixSegment> Segments,
    IReadOnlyList<VoiceFixSegment> Overlap)
{
    public string Name => $"chapter {Chapter.SpinePosition} block {ChapterBlockIndex}";

    public int PassageCount => Segments.Count;
}

/// <summary>
/// Plans the fix-up blocks of a run: included chapters in spine order, blocks in source order
/// within a chapter, and never a block across a chapter boundary or without speech to correct.
/// A block targets <see cref="TargetCharacters"/>, cuts before the substantial narrator passage
/// closest to the target, falls back to a legal paragraph break, and only then to a segment
/// boundary at the hard cap. A chapter's last block takes the remainder.
/// </summary>
internal static class VoiceFixPlanner
{
    /// <summary>The smoke-time tuning point for a block's user-block size.</summary>
    internal const int TargetCharacters = 8000;

    /// <summary>The hard maximum a cut may leave in a block; only a remainder or one huge segment exceeds it.</summary>
    internal const int CapCharacters = 12000;

    /// <summary>How many trailing segments of the previous block ride along as read-only context.</summary>
    internal const int OverlapSegments = 3;

    /// <summary>A block above this many own passages warns and is not split for that reason alone.</summary>
    internal const int PassageWarningThreshold = 25;

    private const int SubstantialNarratorCharacters = 150;

    private const int SpeechTagCharacters = 80;

    private static readonly string[] SpeechTagWords =
    [
        "added", "admitted", "agreed", "announced", "answered", "asked", "began", "called",
        "continued", "cried", "declared", "exclaimed", "explained", "insisted", "interrupted",
        "laughed", "murmured", "muttered", "observed", "pleaded", "protested", "repeated",
        "replied", "responded", "retorted", "said", "sneered", "shouted", "urged", "whispered",
    ];

    public static IReadOnlyList<VoiceFixPlannedBlock> Plan(
        string bookTitle,
        IReadOnlyList<Chapter> includedChapters,
        AnalysisResult analysis,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(bookTitle);
        ArgumentNullException.ThrowIfNull(includedChapters);
        ArgumentNullException.ThrowIfNull(analysis);

        var blocks = new List<VoiceFixPlannedBlock>();
        foreach (Chapter chapter in includedChapters)
        {
            IReadOnlyList<VoiceFixSegment> segments = VoiceFixPrompt.BuildSegments(chapter, analysis);
            if (!segments.Any(segment => segment.IsDialogue))
            {
                continue;
            }

            int chapterEnd = segments[^1].End;
            int start = segments[0].Start;
            int blockIndex = 0;
            List<VoiceFixSegment> previous = [];
            while (start < chapterEnd)
            {
                int end = FindCut(bookTitle, chapter, segments, start, chapterEnd, out CutPath path);
                List<VoiceFixSegment> own = Clip(segments, start, end);
                if (own.Count == 0)
                {
                    break;
                }
                List<VoiceFixSegment> overlap = previous.Count <= OverlapSegments
                    ? previous
                    : previous.Skip(previous.Count - OverlapSegments).ToList();
                VoiceFixUserBlock userBlock = VoiceFixPrompt.RenderUserBlock(
                    bookTitle, chapter, own, overlap);
                var block = new VoiceFixPlannedBlock(
                    chapter,
                    blockIndex,
                    userBlock,
                    start,
                    end,
                    VoiceFixPrompt.RenderUserBlock(bookTitle, chapter, own).Text.Length,
                    own,
                    overlap);
                blocks.Add(block);

                if (own.Count > PassageWarningThreshold)
                {
                    log?.Invoke(
                        $"voice-fix block '{block.Name}': {own.Count} passages exceeds the "
                        + $"{PassageWarningThreshold}-passage diagnostic; the block is not split.");
                }
                if (path == CutPath.SegmentBoundary)
                {
                    log?.Invoke(
                        $"voice-fix block '{block.Name}': no narrator cut or paragraph break within "
                        + $"{CapCharacters} characters; cut at a segment boundary.");
                }

                previous = own;
                start = end;
                blockIndex++;
            }
        }
        return blocks;
    }

    private enum CutPath
    {
        Remainder,
        Narrator,
        Paragraph,
        SegmentBoundary,
    }

    private readonly record struct Candidate(int Offset, int Size);

    private static int FindCut(
        string bookTitle,
        Chapter chapter,
        IReadOnlyList<VoiceFixSegment> segments,
        int start,
        int chapterEnd,
        out CutPath path)
    {
        List<VoiceFixSegment> remaining = Clip(segments, start, chapterEnd);
        if (Measure(bookTitle, chapter, remaining) <= CapCharacters)
        {
            path = CutPath.Remainder;
            return chapterEnd;
        }

        Candidate? narratorCut = null;
        Candidate? paragraphCut = null;
        int fallbackEnd = remaining[0].End;
        int[] breaks = chapter.ParagraphBreaks
            .Where(offset => offset > start && offset <= start + CapCharacters)
            .ToArray();

        for (int index = 0; index < remaining.Count; index++)
        {
            VoiceFixSegment segment = remaining[index];
            List<VoiceFixSegment> prefix = remaining.Take(index).ToList();
            int before = Measure(bookTitle, chapter, prefix);
            int after = Measure(bookTitle, chapter, prefix.Append(segment).ToList());

            if (index > 0
                && segment.IsNarrator
                && before <= CapCharacters
                && IsSubstantialNarrator(chapter, segment))
            {
                narratorCut = Better(narratorCut, new Candidate(segment.Start, before));
            }

            if (segment.IsNarrator)
            {
                int? tagStart = SpeechTagStart(chapter, segment);
                foreach (int offset in breaks)
                {
                    if (offset < segment.Start || offset > segment.End)
                    {
                        continue;
                    }
                    if (tagStart is int blocked && offset > blocked)
                    {
                        continue;
                    }
                    int size = offset == segment.Start
                        ? before
                        : offset == segment.End
                            ? after
                            : Measure(
                                bookTitle,
                                chapter,
                                prefix.Append(new VoiceFixSegment(segment.Start, offset, null, true)).ToList());
                    if (size <= CapCharacters)
                    {
                        paragraphCut = Better(paragraphCut, new Candidate(offset, size));
                    }
                }
            }

            if (after <= CapCharacters)
            {
                fallbackEnd = segment.End;
            }
            else
            {
                break;
            }
        }

        if (narratorCut is Candidate narrator)
        {
            path = CutPath.Narrator;
            return narrator.Offset;
        }
        if (paragraphCut is Candidate paragraph)
        {
            path = CutPath.Paragraph;
            return paragraph.Offset;
        }
        path = CutPath.SegmentBoundary;
        return fallbackEnd;
    }

    private static Candidate? Better(Candidate? current, Candidate candidate)
    {
        if (current is not Candidate existing)
        {
            return candidate;
        }
        int distance = Math.Abs(candidate.Size - TargetCharacters);
        int currentDistance = Math.Abs(existing.Size - TargetCharacters);
        if (distance < currentDistance
            || (distance == currentDistance && candidate.Size < existing.Size))
        {
            return candidate;
        }
        return existing;
    }

    private static bool IsSubstantialNarrator(Chapter chapter, VoiceFixSegment segment)
    {
        string text = chapter.Text[segment.Start..segment.End];
        return text.Length >= SubstantialNarratorCharacters || CountSentenceEnds(text) >= 2;
    }

    private static int CountSentenceEnds(string text)
    {
        int count = 0;
        foreach (char character in text)
        {
            if (character is '.' or '!' or '?' or '…')
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// The offset where a narrator passage's trailing speech tag begins, or null when it has none.
    /// A paragraph cut after that offset would separate the tag from the quote it attributes, so
    /// the fallback skips it. A cut at or before the tag start stays legal because the whole tag
    /// travels with its quote into the next block.
    /// </summary>
    private static int? SpeechTagStart(Chapter chapter, VoiceFixSegment segment)
    {
        if (!segment.IsNarrator)
        {
            return null;
        }
        string text = chapter.Text[segment.Start..segment.End];
        int tailStart = 0;
        for (int index = text.Length - 1; index >= 0; index--)
        {
            if (text[index] is '.' or '!' or '?' or '…')
            {
                tailStart = index + 1;
                break;
            }
        }
        string tail = text[tailStart..];
        int leading = tail.Length - tail.TrimStart().Length;
        tail = tail.Trim();
        if (tail.Length == 0
            || tail.Length > SpeechTagCharacters
            || !LooksLikeSpeechTag(tail))
        {
            return null;
        }
        return segment.Start + tailStart + leading;
    }

    private static bool LooksLikeSpeechTag(string text)
    {
        if (text[^1] is ':' or ',')
        {
            return true;
        }
        if (text[^1] is '.' or '!' or '?' or '…')
        {
            return false;
        }
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = word.Trim(',', ':', ';', '"', '\'', '“', '”', '‘', '’');
            if (SpeechTagWords.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static List<VoiceFixSegment> Clip(
        IReadOnlyList<VoiceFixSegment> segments, int start, int end)
    {
        var clipped = new List<VoiceFixSegment>();
        foreach (VoiceFixSegment segment in segments)
        {
            int clippedStart = Math.Max(segment.Start, start);
            int clippedEnd = Math.Min(segment.End, end);
            if (clippedEnd <= clippedStart)
            {
                continue;
            }
            clipped.Add(clippedStart == segment.Start && clippedEnd == segment.End
                ? segment
                : new VoiceFixSegment(clippedStart, clippedEnd, segment.SpeakerId, segment.IsNarrator));
        }
        return clipped;
    }

    private static int Measure(
        string bookTitle, Chapter chapter, IReadOnlyList<VoiceFixSegment> own) =>
        VoiceFixPrompt.RenderUserBlock(bookTitle, chapter, own).Text.Length;
}
