using System.Text;
using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// The durable analysis checkpoint inside one conversion work tree. It holds the committed
/// review rows only, so a launch can restore them without a conversion and without carrying a
/// cast. The conversion identity owns the file: a fresh import creates a newer work tree, and the
/// previous tree's checkpoint stays orphaned instead of describing a replaced book.
/// </summary>
internal static class AnalysisCheckpointStore
{
    internal static void Save(ConversionWorkTree tree, AnalysisResult result) =>
        AtomicFile.WriteAllBytesAtomic(
            tree.AnalysisCheckpoint,
            Encoding.UTF8.GetBytes(result.ToJson()),
            overwrite: true);

    /// <summary>
    /// The checkpoint of this tree, or null when it is absent, malformed, or unreadable. A
    /// checkpoint that cannot be read is silently no offer: the user runs the analysis again.
    /// </summary>
    internal static AnalysisResult? Load(ConversionWorkTree tree)
    {
        string path = tree.AnalysisCheckpoint;
        if (!File.Exists(path))
            return null;
        try
        {
            return AnalysisResult.FromJson(File.ReadAllText(path), path);
        }
        catch (Exception failure) when (failure is AnalysisFailedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The checkpoint of the newest work tree under the work parent, or null when the parent is
    /// absent, the newest tree holds no checkpoint, or its file cannot be read.
    /// </summary>
    internal static AnalysisResult? LoadNewest(string workParent)
    {
        string? newest;
        try
        {
            if (!Directory.Exists(workParent))
                return null;
            newest = Directory.EnumerateDirectories(workParent)
                .Select(path => (Path: path, Written: Directory.GetLastWriteTimeUtc(path)))
                .OrderByDescending(entry => entry.Written)
                .ThenByDescending(entry => entry.Path, StringComparer.Ordinal)
                .Select(entry => entry.Path)
                .FirstOrDefault();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return newest is null ? null : Load(ConversionWorkTree.Open(newest));
    }
}
