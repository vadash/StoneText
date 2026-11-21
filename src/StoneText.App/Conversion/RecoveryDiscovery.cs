using System.Text.Json;
using Serilog;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
namespace StoneText.App.Conversion;

/// <summary>
/// Enumerates the work parent for offered unfinished conversions, newest committed record first.
/// </summary>
internal static class RecoveryDiscovery
{
    private static readonly ILogger Log =
        Serilog.Log.ForContext("SourceContext", typeof(RecoveryDiscovery).FullName!);

    /// <summary>
    /// Every valid unfinished conversion under the work parent, newest committed record first: a
    /// full pair, or a cleanup-only entry when only the retained finalization marker survived.
    /// Equal write times order by conversion id so discovery is deterministic. Invalid and orphan
    /// folders are ignored and never deleted.
    /// </summary>
    public static IReadOnlyList<UnfinishedConversion> Discover(string workParent)
    {
        if (!Directory.Exists(workParent))
            return [];
        var entries = new List<UnfinishedConversion>();
        try
        {
            foreach (string candidate in Directory.EnumerateDirectories(workParent))
            {
                ConversionWorkTree tree = ConversionWorkTree.Open(candidate);
                if (ConversionRecovery.TryLoad(tree) is { } record)
                {
                    entries.Add(new UnfinishedConversion(
                        record.Tree,
                        record.Snapshot.ConversionId,
                        record.Snapshot.Book.BookStem,
                        record.Snapshot.Book.SourceFileName,
                        record.Recovery.Chunks.Count,
                        record.Snapshot.Chunks.Count,
                        record.Recovery.Finalization switch
                        {
                            { FinalizeComplete: true } => ConversionFinalizeState.Finalized,
                            null => ConversionFinalizeState.None,
                            _ => ConversionFinalizeState.Pending,
                        },
                        record.Recovery.Failure is { Stage: ConversionStage.Cleanup } failure
                            ? failure.Reason
                            : null,
                        record,
                        LastWriteUtc(record.Tree)));
                }
                else if (ConversionRecovery.TryLoadCleanupMarker(tree) is { } marker)
                {
                    // The snapshot is gone, so neither the book's name nor a chunk or part count is
                    // known any more; the offer carries only the conversion identity.
                    entries.Add(new UnfinishedConversion(
                        marker.Tree,
                        marker.ConversionId,
                        string.Empty,
                        string.Empty,
                        0,
                        0,
                        ConversionFinalizeState.Finalized,
                        marker.Recovery.Failure is { Stage: ConversionStage.Cleanup } failure
                            ? failure.Reason
                            : null,
                        null,
                        LastWriteUtc(marker.Tree)));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(
                ex,
                "Recovery discovery stopped early under {WorkParent} with {Candidates} candidate(s).",
                workParent,
                entries.Count);
            return entries;
        }

        return entries
            .OrderByDescending(entry => entry.LastWriteUtc)
            .ThenByDescending(entry => entry.ConversionId, StringComparer.Ordinal)
            .ToArray();
    }

    private static DateTime LastWriteUtc(ConversionWorkTree tree)
    {
        try
        {
            return File.GetLastWriteTimeUtc(tree.Recovery);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not read the last write time for {RecoveryPath}.", tree.Recovery);
            return DateTime.MinValue;
        }
    }
}
