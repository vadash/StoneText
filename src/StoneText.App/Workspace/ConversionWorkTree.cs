using StoneText.App.Audio;
using StoneText.App.Persistence;

namespace StoneText.App.Workspace;

/// <summary>
/// One conversion's work tree: the single owner of its layout. It answers every path inside the
/// tree — absolute for file access, and the durable relative form that the recovery record carries
/// — so no caller rebuilds a path segment or the native naming from a root string. It also owns
/// the child environment that keeps every child process's TEMP inside the tree's tmp area, and the
/// confined deletes that refuse a recorded path leaving the tree.
/// </summary>
internal sealed class ConversionWorkTree
{
    /// <summary>The four areas every conversion work tree contains.</summary>
    internal static readonly IReadOnlyList<string> Areas = ["analysis", "native", "tmp", "anchors"];

    private ConversionWorkTree(string root)
    {
        Root = root;
        ChildEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TEMP"] = Temp,
            ["TMP"] = Temp,
            ["OMP_NUM_THREADS"] = "4",
            ["MKL_NUM_THREADS"] = "4",
            ["OPENBLAS_NUM_THREADS"] = "4",
            ["PYTHONDONTWRITEBYTECODE"] = "1",
        };
    }

    /// <summary>
    /// Owns one existing or about-to-exist work root. The root is normalized once here, so every
    /// path this module answers and every path a caller compares is in the same form.
    /// </summary>
    public static ConversionWorkTree Open(string workRoot) =>
        new(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workRoot)));

    /// <summary>The absolute root of the tree: the parent of every path this module answers.</summary>
    public string Root { get; }

    /// <summary>
    /// A path inside the tree, given the segments below its root. It is the one join, kept here so
    /// a caller that needs a directory this module does not name — a test capturing the tree, a
    /// sweep of an area — still gets a path the module formed rather than one it rebuilt by hand.
    /// </summary>
    public string At(params string[] segments) => Path.Combine([Root, .. segments]);

    /// <summary>The conversion identity of the tree, which is its own folder name.</summary>
    public string ConversionId => Path.GetFileName(Root);

    /// <summary>The temporary area child processes must use for TEMP and TMP.</summary>
    public string Temp => Path.Combine(Root, "tmp");

    /// <summary>Where committed native audio and its per-chunk records live.</summary>
    public string Native => Path.Combine(Root, "native");

    /// <summary>Where canonical Calibre TXT, its chapter index, and analysis files live.</summary>
    public string AnalysisDirectory => Path.Combine(Root, "analysis");

    /// <summary>Where persisted designed-voice anchors shared by workers and resumes live.</summary>
    public string Anchors => Path.Combine(Root, "anchors");

    /// <summary>The conversion-owned Calibre work directory.</summary>
    public string CalibreDirectory => Path.Combine(AnalysisDirectory, "calibre");

    /// <summary>The canonical plain UTF-8 Calibre TXT.</summary>
    public string CalibreText => Path.Combine(CalibreDirectory, "book.txt");

    /// <summary>The persisted Calibre chapter index beside the TXT.</summary>
    public string CalibreChapterIndex => Path.Combine(CalibreDirectory, "chapters.json");

    /// <summary>The analysis files of this conversion: worker input, output, and result.</summary>
    public AnalysisFiles Analysis => new(
        Path.Combine(Root, "analysis", "input.json"),
        Path.Combine(Root, "analysis", "output"),
        Path.Combine(Root, "analysis", "result.json"));

    /// <summary>The committed analysis the next launch restores before casting.</summary>
    public string AnalysisCheckpoint => Path.Combine(AnalysisDirectory, "analysis-checkpoint.json");

    /// <summary>The immutable conversion checkpoint: the one file that freezes the book.</summary>
    public string Snapshot => Path.Combine(Root, "snapshot.json");

    /// <summary>
    /// The plain cover file name for a cover whose bytes sniff to a known image type: the type
    /// the bytes actually are decides the extension, so the name and the embedded picture agree
    /// even when the package misdeclared its cover.
    /// </summary>
    public static string CoverFileName(byte[] imageBytes, string? declaredMediaType) =>
        VorbisPicture.MediaTypeFor(imageBytes, declaredMediaType) switch
        {
            "image/png" => "cover.png",
            "image/webp" => "cover.webp",
            "image/gif" => "cover.gif",
            _ => "cover.jpg",
        };

    /// <summary>
    /// Writes the package cover into the tree root under its plain file name and returns that
    /// name, the durable form the checkpoint stores. The tree root keeps the cover beside the
    /// checkpoint, so a resume finds it after the source EPUB has moved.
    /// </summary>
    public string WriteCoverImage(byte[] imageBytes, string? declaredMediaType)
    {
        string fileName = CoverFileName(imageBytes, declaredMediaType);
        AtomicFile.WriteAllBytesAtomic(Path.Combine(Root, fileName), imageBytes, overwrite: true);
        return fileName;
    }

    /// <summary>
    /// The absolute path of the cover a checkpoint names, or null when the name is not a plain
    /// cover file in this tree. A checkpoint written before covers were copied into the tree
    /// names the EPUB-internal path, which never resolves here and reads as no cover.
    /// </summary>
    public string? RecordedCover(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || !string.Equals(Path.GetFileName(relativePath), relativePath, StringComparison.Ordinal)
            || !relativePath.StartsWith("cover.", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
        return IsInside(Root, fullPath) && File.Exists(fullPath) ? fullPath : null;
    }

    /// <summary>The unfinished-conversion record: the committed chunks plus the failure, if any.</summary>
    public string Recovery => Path.Combine(Root, "recovery.json");

    /// <summary>One named file inside the temporary area, where M4B AAC parts are kept until packaging.</summary>
    public string TempFile(string fileName) => Path.Combine(Temp, fileName);

    /// <summary>The durable work-root-relative form of one temporary-area file.</summary>
    public static string RelativeTempPath(string fileName) => "tmp/" + fileName;

    /// <summary>The committed native audio of one chunk, in the container the chunk's provider writes.</summary>
    public string NativeAudio(string chunkId, string container) =>
        Path.Combine(Native, chunkId + Extension(container));

    public string NativeRecord(string chunkId) => Path.Combine(Native, chunkId + ".json");

    /// <summary>The half-written sibling a synthesis request leaves when it is interrupted.</summary>
    public string NativeAudioTemporary(string chunkId, string container) =>
        NativeAudio(chunkId, container) + ".tmp";

    /// <summary>
    /// The durable work-root-relative audio path the recovery record stores. It is data, not a
    /// display string: recovery validation compares a recorded value against this form.
    /// </summary>
    public static string RelativeNativeAudio(string chunkId, string container) =>
        "native/" + chunkId + Extension(container);

    /// <summary>The absolute path of a recorded native audio path, or null when it escapes the tree.</summary>
    public string? RecordedNativeAudio(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath))
            return null;
        string fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
        return IsInside(Native, fullPath) ? fullPath : null;
    }

    /// <summary>
    /// The environment every child process of this conversion runs with: TEMP and TMP stay inside
    /// the owned tree, the numeric-library thread counts are pinned before torch loads (inter-op
    /// is set in-process by the worker), and a portable install never writes bytecode caches into
    /// its own folder.
    /// </summary>
    public IReadOnlyDictionary<string, string> ChildEnvironment { get; }

    /// <summary>
    /// Deletes one record-named file only when the resolved path stays inside the tree's native or
    /// tmp area. An absolute path, or one escaping through <c>..</c>, is ignored and never
    /// followed.
    /// </summary>
    public void DeleteRecordedFile(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath))
            return;
        string fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
        if (!IsInside(Native, fullPath) && !IsInside(Temp, fullPath))
            return;
        AtomicFile.DeleteQuietly(fullPath);
    }

    /// <summary>
    /// Removes everything one rejected chunk left in the native area: its audio in every measured
    /// container, its record, and the temporary an interrupted request wrote.
    /// </summary>
    public void DeleteNativeAudio(string chunkId)
    {
        foreach (string container in Conversion.NativeAudio.Containers)
        {
            AtomicFile.DeleteQuietly(NativeAudio(chunkId, container));
            AtomicFile.DeleteQuietly(NativeAudioTemporary(chunkId, container));
        }
        AtomicFile.DeleteQuietly(NativeRecord(chunkId));
    }

    private static string Extension(string container)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        return "." + container;
    }

    private static bool IsInside(string area, string fullPath)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(area)) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The analysis file locations inside one conversion's work tree.</summary>
internal sealed record AnalysisFiles(string InputFile, string OutputDirectory, string ResultFile);
