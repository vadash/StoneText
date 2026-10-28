using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// Deletion of the native files the recovery record no longer proves: every audio and record in
/// the native area that no validated entry claims, plus every leftover temporary in the tree. The
/// work tree owns the layout and the confined delete; this module owns the sweep.
/// </summary>
internal static class RecoveryCleanup
{
    internal static void RemoveUnrecordedNativeFiles(
        ConversionWorkTree tree, IReadOnlyList<RecoveryChunk> entries)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RecoveryChunk entry in entries)
        {
            keep.Add(Path.GetFullPath(tree.NativeAudio(entry.ChunkId, entry.Format.Container)));
            keep.Add(Path.GetFullPath(tree.NativeRecord(entry.ChunkId)));
        }
        if (Directory.Exists(tree.Native))
        {
            foreach (string file in Directory.EnumerateFiles(tree.Native, "*", SearchOption.TopDirectoryOnly))
            {
                if (!keep.Contains(Path.GetFullPath(file)))
                    AtomicFile.DeleteQuietly(file);
            }
        }
        RemoveTemporaryFiles(tree.Root);
    }

    internal static void RemoveTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (string file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories))
            AtomicFile.DeleteQuietly(file);
    }
}
