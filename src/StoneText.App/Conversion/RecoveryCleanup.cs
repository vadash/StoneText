using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
namespace StoneText.App.Conversion;

/// <summary>
/// Deletion of records and audio that validation rejected, confined to the work root's own areas.
/// </summary>
internal static class RecoveryCleanup
{
    internal static void RemoveUnrecordedNativeFiles(string workRoot, IReadOnlyList<RecoveryChunk> entries)
    {
        string native = ConversionWorkspace.NativeDirectory(workRoot);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RecoveryChunk entry in entries)
        {
            keep.Add(Path.GetFullPath(ConversionWorkspace.NativeAudioPath(workRoot, entry.ChunkId)));
            keep.Add(Path.GetFullPath(ConversionWorkspace.NativeRecordPath(workRoot, entry.ChunkId)));
        }
        if (Directory.Exists(native))
        {
            foreach (string file in Directory.EnumerateFiles(native, "*", SearchOption.TopDirectoryOnly))
            {
                if (!keep.Contains(Path.GetFullPath(file)))
                    AtomicFile.DeleteQuietly(file);
            }
        }
        RemoveTemporaryFiles(workRoot);
    }

    internal static void RemoveTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (string file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories))
            AtomicFile.DeleteQuietly(file);
    }

    internal static void DeleteEntryFiles(string workRoot, RecoveryChunk entry)
    {
        DeleteWithinWorkArea(workRoot, entry.RelativeNativePath);
        DeleteWithinWorkArea(workRoot, "native/" + entry.ChunkId + ".mp3");
        DeleteWithinWorkArea(workRoot, "native/" + entry.ChunkId + ".json");
        DeleteWithinWorkArea(workRoot, "native/" + entry.ChunkId + ".mp3.tmp");
    }

    /// <summary>
    /// Deletes one record-named file only when the resolved path stays inside the work root's
    /// native or tmp area. Absolute paths and paths escaping through <c>..</c> are ignored, never
    /// followed.
    /// </summary>
    internal static void DeleteWithinWorkArea(string workRoot, string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath))
            return;
        string fullPath = Path.GetFullPath(Path.Combine(workRoot, relativePath));
        string native = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ConversionWorkspace.NativeDirectory(workRoot)));
        string tmp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ConversionWorkspace.TempPath(workRoot)));
        string nativePrefix = native + Path.DirectorySeparatorChar;
        string tmpPrefix = tmp + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(nativePrefix, StringComparison.OrdinalIgnoreCase)
            && !fullPath.StartsWith(tmpPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (File.Exists(fullPath))
            AtomicFile.DeleteQuietly(fullPath);
    }
}
