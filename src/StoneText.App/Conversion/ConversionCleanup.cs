using System.Text.Json;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The one place that deletes a conversion's owned work tree, after a successful run and on a
/// discard. It removes exactly one conversion's owned work tree after proving the work root is
/// that conversion's own direct child of the work parent. The finalization record in recovery.json
/// is the cleanup marker: it is deleted last, after every other file of the tree, so a crash or a
/// failure at any point leaves a state whose only remaining offer is cleanup again — never a
/// re-export, resynthesis, or re-finalization. Deletion is idempotent: an item already gone is
/// skipped, so a retry after a partial delete finishes normally. No path is guessed and no
/// directory is classified as deletable: the tree is the identity-validated work root, and
/// reparse points are refused rather than followed.
/// </summary>
internal static class ConversionCleanup
{
    /// <summary>
    /// Removes the conversion's work root: the four work areas, the snapshot, any other leftover
    /// of the root, and the recovery marker last, then the emptied root itself. The work parent is
    /// never deleted. A root whose identity no longer reads as this conversion, or one that is not
    /// a direct child of the work parent, is refused untouched.
    /// </summary>
    public static void Run(ConversionWorkTree tree, string workParent)
    {
        string fullRoot = tree.Root;
        string fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workParent));
        ConversionRecoveryRecord? pair = ConversionRecovery.TryLoad(tree);
        string? provenId = pair?.Snapshot.ConversionId
            ?? ConversionRecovery.TryLoadCleanupMarker(tree)?.ConversionId;
        if (provenId is null
            || !string.Equals(tree.ConversionId, provenId, StringComparison.Ordinal)
            || !string.Equals(Path.GetDirectoryName(fullRoot), fullParent, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConversionCleanupException(
                "The unfinished conversion is no longer readable, so its working data was not deleted; it remains and still blocks a new book. Reload and try again.");
        }

        try
        {
            RequireNotReparsePoint(fullRoot);
            foreach (string area in ConversionWorkTree.Areas)
            {
                string areaPath = Path.Combine(fullRoot, area);
                if (!Directory.Exists(areaPath))
                    continue;
                if (!string.Equals(
                    Path.GetDirectoryName(Path.GetFullPath(areaPath)), fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ConversionCleanupException(
                        "Refusing to clean up: an area resolves outside the conversion work root, "
                        + $"so the unfinished conversion remains and still blocks a new book ({areaPath}).");
                }
                RequireNotReparsePoint(areaPath);
                Directory.Delete(areaPath, recursive: true);
            }

            if (File.Exists(tree.Snapshot))
                File.Delete(tree.Snapshot);

            // Anything else inside the owned root is this conversion's own residue from an earlier
            // partial delete, so the retry removes it; the marker stays for last.
            string recoveryPath = tree.Recovery;
            if (Directory.Exists(fullRoot))
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(fullRoot))
                {
                    if (string.Equals(Path.GetFullPath(entry), Path.GetFullPath(recoveryPath), StringComparison.OrdinalIgnoreCase))
                        continue;
                    RequireNotReparsePoint(entry);
                    if (Directory.Exists(entry))
                        Directory.Delete(entry, recursive: true);
                    else
                        File.Delete(entry);
                }
            }

            if (File.Exists(recoveryPath))
                File.Delete(recoveryPath);
            if (Directory.Exists(fullRoot))
                Directory.Delete(fullRoot, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConversionCleanupException(
                "The unfinished conversion remains and still blocks a new book; its working data could not be deleted: "
                + ex.Message,
                ex);
        }
    }

    /// <summary>
    /// Records a cleanup failure in the retained marker so the pending state names its problem
    /// after a restart; the write is best effort and never replaces the reported failure.
    /// </summary>
    public static void RecordFailure(ConversionWorkTree tree, string reason)
    {
        string recoveryPath = tree.Recovery;
        RecoveryDocument? document;
        try
        {
            if (!File.Exists(recoveryPath))
                return;
            document = JsonSerializer.Deserialize<RecoveryDocument>(
                File.ReadAllBytes(recoveryPath), ConversionJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return;
        }
        if (document is null || string.IsNullOrEmpty(document.ConversionId))
            return;

        var failure = new RecoveryFailure(ConversionStage.Cleanup, null, null, null, reason);
        new ConversionRecoveryLedger(
            recoveryPath,
            document.ConversionId,
            document.SnapshotSha256,
            document.Chunks,
            document.Parts ?? [],
            document.Phase,
            document.Finalization).WriteFailureBestEffort(failure);
    }

    /// <summary>
    /// A reparse point is a junction or link out of the owned tree: following it would delete
    /// something this conversion does not own, so the whole attempt is refused instead.
    /// </summary>
    private static void RequireNotReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ConversionCleanupException(
                "Refusing to clean up: the conversion work tree contains a reparse point, "
                + $"so the unfinished conversion remains and still blocks a new book ({path}).");
        }
    }
}
