using System.Globalization;
using StoneText.App.Audio;
using StoneText.App.Text;
using StoneText.App.Workspace;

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
    IReadOnlyList<SynthesisChunk> Chunks);

/// <summary>One nonempty chapter's export identity: its numeric base and its parts in order.</summary>
internal sealed record PlannedChapter(
    int ChapterOrdinal,
    int SpineIndex,
    string? Title,
    long CharacterCount,
    int BaseFileNumber,
    IReadOnlyList<SynthesisChunk> Chunks,
    IReadOnlyList<PlannedPart> Parts);

/// <summary>The whole book's export plan: parts in export order, and the one zero-padding width.</summary>
internal sealed record PartPlan(
    IReadOnlyList<PlannedChapter> Chapters,
    IReadOnlyList<PlannedPart> Parts,
    int NamingWidth)
{
    public int TotalParts => Parts.Count;
}

/// <summary>
/// The one deterministic part plan of a frozen conversion. The 54,000-character constant is
/// fixed code policy — an approximate hour of narration, not a user setting and not a measured
/// rate. A nonempty chapter with C characters and N ordered synthesis chunks starts as
/// P = min(N, max(1, ceiling(C / 54,000))) contiguous groups; every group has floor(N/P)
/// chunks and the first N mod P groups get one extra. A boundary never falls inside a chunk, a
/// single oversized chunk stays one intact part, and an empty-speech chapter produces no part
/// and consumes no number. The length groups are only the starting point: one part is one
/// FFmpeg process spawn, so any group whose joined, quoted command line would reach
/// <see cref="PlanningCommandLineBudget"/> characters is halved at its midpoint until it fits,
/// well clear of CreateProcessW's 32,767-character limit. File numbers are deterministic from
/// the frozen snapshot alone: chapter base = chapter number × 100, part file = base + zero-based
/// part index, budget-driven extra parts stay inside the chapter's own 100-number block, the
/// next chapter starts at the next multiple of 100 above the preceding chapter's final number,
/// and the whole book shares one zero-padding width of at least six digits.
/// </summary>
internal static class ChapterPartPlanner
{
    /// <summary>Fixed planning policy, not a configuration value.</summary>
    public const int PlanningCharactersPerPart = 54_000;

    /// <summary>
    /// Fixed command-line budget for one planned part. A group whose FFmpeg argument line would
    /// reach this many characters is split again, so a planned part stays clear of the
    /// 32,767-character limit Windows puts on one process's command line.
    /// </summary>
    public const int PlanningCommandLineBudget = 30_000;

    /// <summary>
    /// The DATA root the single-argument plan assumes. A caller that plans without a filesystem
    /// layout — a test fixture — still gets real command-line arithmetic; this synthetic root is
    /// longer than the portable install's own data folder, so the estimate never understates the
    /// line the export spawns.
    /// </summary>
    private const string PlanningFallbackDataRoot =
        @"C:\Users\owner\AppData\Local\Programs\StoneText\StoneText-6.0.0-win-x64\data";

    /// <summary>
    /// A conservative allowance for the quoted executable CreateProcess receives ahead of the
    /// argument line: a full 260-character path, its two quotes, and the separating space.
    /// </summary>
    private const int PlanningExecutableAllowance = 263;

    /// <summary>A fixed stand-in for the GUIDs in the temporary output and filter-graph names.</summary>
    private const string PlanningGuid = "00000000000000000000000000000000";

    /// <summary>
    /// Plans against <see cref="PlanningFallbackDataRoot"/>. The export always plans against its
    /// own DATA root; this form exists for callers that hold no filesystem layout.
    /// </summary>
    public static PartPlan Plan(ConversionSnapshot snapshot) => Plan(snapshot, PlanningFallbackDataRoot);

    /// <summary>
    /// Plans the whole book against the layout under one DATA root, because the command-line
    /// budget measures the real absolute chunk and output paths the export will spawn.
    /// </summary>
    public static PartPlan Plan(ConversionSnapshot snapshot, string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var chunksBySpine = new Dictionary<int, SynthesisChunk[]>();
        foreach (IGrouping<int, SynthesisChunk> group in snapshot.Chunks.GroupBy(chunk => chunk.SpineIndex))
        {
            chunksBySpine[group.Key] = group.OrderBy(chunk => chunk.Index).ToArray();
        }

        int step = OutputPolicy.NamingChapterStep;
        var drafts = new List<DraftChapter>();
        var seenSpines = new HashSet<int>();
        int nextBase = step;
        int chapterOrdinal = 0;
        int maxFileNumber = 0;
        foreach (SnapshotChapter chapter in snapshot.Chapters)
        {
            if (!seenSpines.Add(chapter.SpineIndex))
                continue;
            if (!chunksBySpine.TryGetValue(chapter.SpineIndex, out SynthesisChunk[]? chunks) || chunks.Length == 0)
                continue;

            chapterOrdinal++;
            long characters = chunks.Sum(chunk => (long)UnicodeText.ScalarCount(chunk.Text));
            int partCount = PartsFor(characters, chunks.Length);
            int baseNumber = nextBase;
            int finalNumber = baseNumber + partCount - 1;
            maxFileNumber = Math.Max(maxFileNumber, finalNumber);
            nextBase = (((finalNumber / step) + 1) * step);
            drafts.Add(new DraftChapter(
                chapterOrdinal, chapter.SpineIndex, chapter.Title, characters, baseNumber, chunks, partCount));
        }

        int width = Math.Max(
            snapshot.OutputPolicy.NamingWidth,
            maxFileNumber == 0 ? 1 : maxFileNumber.ToString(CultureInfo.InvariantCulture).Length);
        EstimatePaths paths = PathsFor(snapshot, dataRoot);

        var chapters = new List<PlannedChapter>(drafts.Count);
        var allParts = new List<PlannedPart>(drafts.Sum(chapter => chapter.PartCount));
        int trackNumber = 1;
        foreach (DraftChapter draft in drafts)
        {
            string baseStem = Number(draft.BaseFileNumber, width);
            var budget = new PartBudget(
                baseStem,
                trackNumber + draft.Chunks.Length,
                snapshot.OutputPolicy,
                paths,
                AlbumOf(snapshot),
                ArtistOf(snapshot),
                draft.Title,
                CoverOf(snapshot, paths.TempDirectory));
            List<SynthesisChunk[]> runs = FitCommandLineBudget(draft.Chunks, draft.PartCount, budget);
            var parts = new List<PlannedPart>(runs.Count);
            for (int partIndex = 0; partIndex < runs.Count; partIndex++)
            {
                int number = draft.BaseFileNumber + partIndex;
                string stem = Number(number, width);
                var planned = new PlannedPart(
                    stem,
                    stem + PartExtension(snapshot.OutputPolicy),
                    number,
                    draft.ChapterOrdinal,
                    draft.SpineIndex,
                    partIndex,
                    runs.Count,
                    trackNumber++,
                    runs[partIndex]);
                parts.Add(planned);
                allParts.Add(planned);
            }
            chapters.Add(new PlannedChapter(
                draft.ChapterOrdinal,
                draft.SpineIndex,
                draft.Title,
                draft.CharacterCount,
                draft.BaseFileNumber,
                draft.Chunks,
                parts));
        }

        return new PartPlan(chapters, allParts, width);
    }

    /// <summary>
    /// The length-based part count: P = min(chunk count, max(1, ceiling(characters / 54,000))).
    /// It is only the starting point; the command-line budget can split these groups further.
    /// </summary>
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

    /// <summary>
    /// The command-line length the export would spawn for one planned part: the quoted executable
    /// prefix plus the exact argument vector <see cref="BundledOpusPartEncoder.EncodeArguments"/>
    /// builds, every argument quoted by <see cref="ToolProcess.QuoteArgument"/> and joined by one
    /// space. The single-argument plan measures with
    /// <see cref="PlanningFallbackDataRoot"/>, so a fixture gets the same arithmetic it plans by.
    /// </summary>
    internal static int EstimatedCommandLineLength(ConversionSnapshot snapshot, PlannedPart part) =>
        Estimate(
            [.. part.Chunks],
            new PartBudget(
                part.FileStem,
                part.TrackNumber,
                snapshot.OutputPolicy,
                PathsFor(snapshot, PlanningFallbackDataRoot),
                AlbumOf(snapshot),
                ArtistOf(snapshot),
                snapshot.Chapters.FirstOrDefault(chapter => chapter.SpineIndex == part.SpineIndex)?.Title,
                CoverOf(snapshot, PathsFor(snapshot, PlanningFallbackDataRoot).TempDirectory)));

    /// <summary>
    /// The chapter's chunk runs after the spawn budget is applied. The length groups start the
    /// plan; a run whose estimated command line reaches <see cref="PlanningCommandLineBudget"/>
    /// characters is halved at its midpoint and both halves are measured again, so no boundary
    /// ever falls inside a chunk. A one-chunk run cannot be halved and stays intact. A split that
    /// would push the chapter past its own 100-number file block is an error, never a silently
    /// relocated file name.
    /// </summary>
    private static List<SynthesisChunk[]> FitCommandLineBudget(
        SynthesisChunk[] chunks, int partCount, PartBudget budget)
    {
        int[] sizes = GroupSizes(chunks.Length, partCount);
        var runs = new List<SynthesisChunk[]>(partCount);
        int cursor = 0;
        foreach (int size in sizes)
        {
            runs.Add(chunks[cursor..(cursor + size)]);
            cursor += size;
        }

        for (int index = 0; index < runs.Count; index++)
        {
            while (runs[index].Length > 1 && Estimate(runs[index], budget) >= PlanningCommandLineBudget)
            {
                if (runs.Count >= OutputPolicy.NamingChapterStep)
                {
                    throw new InvalidOperationException(
                        $"Chapter base {budget.Stem} needs more than {OutputPolicy.NamingChapterStep} parts to keep every "
                        + $"FFmpeg command line under {PlanningCommandLineBudget} characters, which leaves its "
                        + $"{OutputPolicy.NamingChapterStep}-number file block.");
                }
                int middle = runs[index].Length / 2;
                SynthesisChunk[] run = runs[index];
                runs[index] = run[..middle];
                runs.Insert(index + 1, run[middle..]);
            }
        }
        return runs;
    }

    /// <summary>
    /// The one estimate: the absolute native path of every chunk in the run, the positive seam
    /// gaps the graph pads into its source streams, the filter-graph script, and the fixed encode
    /// options, exactly as the encoder builds them for a part with this stem and track number.
    /// </summary>
    private static int Estimate(SynthesisChunk[] chunks, PartBudget budget)
    {
        string extension = "." + new string('w', budget.Paths.ExtensionLength - 1);
        var sources = new List<string>(chunks.Length);
        var gaps = new List<int>(chunks.Length);
        foreach (SynthesisChunk chunk in chunks)
        {
            sources.Add(Path.Combine(budget.Paths.NativeDirectory, chunk.ChunkId + extension));
            gaps.Add(budget.Policy.GapAfterMs(chunk.Seam));
        }

        bool isM4b = budget.Policy.IsM4bAac;
        string destination = isM4b
            ? Path.Combine(budget.Paths.TempDirectory, budget.Stem + ".m4a")
            : Path.Combine(budget.Paths.BookDirectory, budget.Stem + ".opus");
        string temporary = destination + "." + PlanningGuid + ".tmp";
        var request = new PartEncodingRequest(
            temporary,
            sources,
            budget.Paths.TempDirectory,
            budget.Policy.NominalBitrateBps,
            budget.Policy.CompressionLevel,
            budget.Stem,
            budget.TrackNumber)
        {
            GapAfterSourceMs = gaps,
            Album = isM4b ? null : budget.Album,
            Artist = isM4b ? null : budget.Artist,
            ChapterTitle = isM4b ? null : budget.ChapterTitle,
            TrackTotal = isM4b ? null : budget.TrackNumber,
            CoverImagePath = isM4b ? null : budget.CoverImagePath,
            Container = budget.Policy.Container,
        };
        string graphPath = BundledOpusPartEncoder.FilterGraphPath(
            budget.Paths.TempDirectory, temporary, PlanningGuid);
        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);
        return PlanningExecutableAllowance
            + string.Join(' ', arguments.Select(ToolProcess.QuoteArgument)).Length;
    }

    private static EstimatePaths PathsFor(ConversionSnapshot snapshot, string dataRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        string workRoot = Path.Combine(root, "work", snapshot.ConversionId);
        return new EstimatePaths(
            Path.Combine(workRoot, "native"),
            Path.Combine(workRoot, "tmp"),
            Path.Combine(
                root,
                BookOutput.RootFolderName,
                BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId)),
            snapshot.Synthesis.Providers.Count == 0
                ? ".wav".Length
                : snapshot.Synthesis.Providers.Max(provider => provider.NativeFormat.Container.Length + 1));
    }

    private static string PartExtension(OutputPolicy policy) => policy.IsM4bAac ? ".m4a" : ".opus";

    private static string AlbumOf(ConversionSnapshot snapshot) => snapshot.Book.EffectiveAlbum;

    private static string? ArtistOf(ConversionSnapshot snapshot) => snapshot.Book.EffectiveArtist;

    private static string? CoverOf(ConversionSnapshot snapshot, string tempDirectory) =>
        string.IsNullOrEmpty(snapshot.Book.CoverImagePath)
            ? null
            : Path.Combine(tempDirectory, Path.GetFileName(snapshot.Book.CoverImagePath));

    private static string Number(int fileNumber, int width) =>
        fileNumber.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private sealed record DraftChapter(
        int ChapterOrdinal,
        int SpineIndex,
        string? Title,
        long CharacterCount,
        int BaseFileNumber,
        SynthesisChunk[] Chunks,
        int PartCount);

    /// <summary>What one part's estimate needs beyond its own chunks: its name, track, its player
    /// tags, and the real layout. The tag values travel in the ffmetadata file, so only their
    /// presence changes the measured vector, by the one fixed metadata input.</summary>
    private sealed record PartBudget(
        string Stem,
        int TrackNumber,
        OutputPolicy Policy,
        EstimatePaths Paths,
        string? Album,
        string? Artist,
        string? ChapterTitle,
        string? CoverImagePath);

    /// <summary>The absolute export layout one DATA root implies, and the longest native extension.</summary>
    private sealed record EstimatePaths(
        string NativeDirectory,
        string TempDirectory,
        string BookDirectory,
        int ExtensionLength);
}
