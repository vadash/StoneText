using System.Globalization;
using StoneText.App.Text;

namespace StoneText.App.Conversion;

/// <summary>One exported audio part: a contiguous run of a chapter's ordered chunks.</summary>
internal sealed record PlannedPart(
    string FileStem,
    string FileName,
    int FileNumber,
    int ChapterOrdinal,
    int SpineIndex,
    int PartIndex,
    int PartCount,
    int TrackNumber,
    IReadOnlyList<SnapshotChunk> Chunks);

/// <summary>One nonempty chapter's export identity: its numeric base and its parts in order.</summary>
internal sealed record PlannedChapter(
    int ChapterOrdinal,
    int SpineIndex,
    string SourceHref,
    string? Title,
    long CharacterCount,
    int BaseFileNumber,
    IReadOnlyList<SnapshotChunk> Chunks,
    IReadOnlyList<PlannedPart> Parts);

/// <summary>The whole book's export plan: parts in export order, and the one zero-padding width.</summary>
internal sealed record PartPlan(
    IReadOnlyList<PlannedChapter> Chapters,
    IReadOnlyList<PlannedPart> Parts,
    int NamingWidth)
{
    public int TotalParts => Parts.Count;

    public PlannedPart? PartByFileName(string fileName) =>
        Parts.FirstOrDefault(part => string.Equals(part.FileName, fileName, StringComparison.Ordinal));
}

/// <summary>
/// The one deterministic part plan of a frozen conversion. The 54,000-character constant is
/// fixed code policy — an approximate hour of narration, not a user setting and not a measured
/// rate. A nonempty chapter with C characters and N ordered synthesis chunks becomes
/// P = min(N, max(1, ceiling(C / 54,000))) contiguous groups; every group has floor(N/P)
/// chunks and the first N mod P groups get one extra. A boundary never falls inside a chunk, a
/// single oversized chunk stays one intact part, and an empty-speech chapter produces no part
/// and consumes no number. File numbers are deterministic from the frozen snapshot alone:
/// chapter base = chapter number × 100, part file = base + zero-based part index, the next
/// chapter starts at the next multiple of 100 above the preceding chapter's final number, and
/// the whole book shares one zero-padding width of at least six digits.
/// </summary>
internal static class ChapterPartPlanner
{
    /// <summary>Fixed planning policy, not a configuration value.</summary>
    public const int PlanningCharactersPerPart = 54_000;

    public static PartPlan Plan(ConversionSnapshot snapshot)
    {
        var chunksBySpine = new Dictionary<int, SnapshotChunk[]>();
        foreach (IGrouping<int, SnapshotChunk> group in snapshot.Chunks.GroupBy(chunk => chunk.ChapterSpineIndex))
        {
            chunksBySpine[group.Key] = group.OrderBy(chunk => chunk.Index).ToArray();
        }

        int step = OutputPolicy.NamingChapterStep;
        var drafts = new List<DraftChapter>();
        var seenSpines = new HashSet<int>();
        int nextBase = step;
        int chapterOrdinal = 0;
        int trackNumber = 1;
        foreach (SnapshotChapter chapter in snapshot.Chapters)
        {
            if (!seenSpines.Add(chapter.SpineIndex))
                continue;
            if (!chunksBySpine.TryGetValue(chapter.SpineIndex, out SnapshotChunk[]? chunks) || chunks.Length == 0)
                continue;

            chapterOrdinal++;
            long characters = chunks.Sum(chunk => (long)UnicodeText.ScalarCount(chunk.Text));
            int partCount = PartsFor(characters, chunks.Length);
            int baseNumber = nextBase;
            int[] sizes = GroupSizes(chunks.Length, partCount);
            var parts = new List<DraftPart>(partCount);
            int cursor = 0;
            for (int partIndex = 0; partIndex < partCount; partIndex++)
            {
                SnapshotChunk[] members = chunks[cursor..(cursor + sizes[partIndex])];
                cursor += sizes[partIndex];
                parts.Add(new DraftPart(
                    baseNumber + partIndex, chapterOrdinal, chapter.SpineIndex, partIndex, partCount, trackNumber++, members));
            }
            int finalNumber = baseNumber + partCount - 1;
            nextBase = (((finalNumber / step) + 1) * step);
            drafts.Add(new DraftChapter(
                chapterOrdinal, chapter.SpineIndex, chapter.SourceHref, chapter.Title, characters, baseNumber, chunks, parts));
        }

        int maxFileNumber = drafts.Count == 0 ? 0 : drafts[^1].Parts[^1].FileNumber;
        int width = Math.Max(
            snapshot.OutputPolicy.Naming.Width,
            maxFileNumber == 0 ? 1 : maxFileNumber.ToString(CultureInfo.InvariantCulture).Length);

        var chapters = new List<PlannedChapter>(drafts.Count);
        var allParts = new List<PlannedPart>(drafts.Sum(chapter => chapter.Parts.Count));
        foreach (DraftChapter draft in drafts)
        {
            var parts = new List<PlannedPart>(draft.Parts.Count);
            foreach (DraftPart part in draft.Parts)
            {
                string stem = part.FileNumber.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                var planned = new PlannedPart(
                    stem,
                    stem + ".opus",
                    part.FileNumber,
                    part.ChapterOrdinal,
                    part.SpineIndex,
                    part.PartIndex,
                    part.PartCount,
                    part.TrackNumber,
                    part.Chunks);
                parts.Add(planned);
                allParts.Add(planned);
            }
            chapters.Add(new PlannedChapter(
                draft.ChapterOrdinal,
                draft.SpineIndex,
                draft.SourceHref,
                draft.Title,
                draft.CharacterCount,
                draft.BaseFileNumber,
                draft.Chunks,
                parts));
        }

        return new PartPlan(chapters, allParts, width);
    }

    /// <summary>The exact formula: P = min(chunk count, max(1, ceiling(characters / 54,000))).</summary>
    public static int PartsFor(long characterCount, int chunkCount)
    {
        if (chunkCount <= 0)
            return 0;
        long byLength = Math.Max(1L, (characterCount + PlanningCharactersPerPart - 1) / PlanningCharactersPerPart);
        return (int)Math.Min(chunkCount, byLength);
    }

    /// <summary>floor(N/P) chunks per group, with the first N mod P groups one chunk larger.</summary>
    public static int[] GroupSizes(int chunkCount, int partCount)
    {
        if (partCount <= 0 || partCount > chunkCount)
            throw new ArgumentOutOfRangeException(nameof(partCount), $"{partCount} parts cannot cover {chunkCount} chunks.");
        int baseSize = chunkCount / partCount;
        int remainder = chunkCount % partCount;
        var sizes = new int[partCount];
        for (int index = 0; index < partCount; index++)
            sizes[index] = baseSize + (index < remainder ? 1 : 0);
        return sizes;
    }

    private sealed record DraftPart(
        int FileNumber,
        int ChapterOrdinal,
        int SpineIndex,
        int PartIndex,
        int PartCount,
        int TrackNumber,
        IReadOnlyList<SnapshotChunk> Chunks);

    private sealed record DraftChapter(
        int ChapterOrdinal,
        int SpineIndex,
        string SourceHref,
        string? Title,
        long CharacterCount,
        int BaseFileNumber,
        IReadOnlyList<SnapshotChunk> Chunks,
        IReadOnlyList<DraftPart> Parts);
}
