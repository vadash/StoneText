using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The final part of a conversion: verify that every recorded part file is still the bytes the
/// export committed, build the exported metadata record once, and write the two metadata copies.
/// An existing copy with different bytes is overwritten only when it is the conversion's own
/// stale copy — a copy an earlier finalize attempt committed, whose content hash the recovery
/// record still holds — and any other differing copy is a visible failure that leaves the file
/// untouched. Each copy is attempted even when the other fails, and each outcome is recorded in
/// recovery.json so a resumed conversion writes only the missing or the conversion's own stale
/// copy. This phase performs no cleanup, so a finalized conversion stays unfinished.
/// </summary>
internal static class ConversionFinalization
{
    /// <summary>
    /// Verifies the exported parts, writes both metadata copies, and returns the committed state.
    /// A part that no longer matches its record, or a metadata copy that could not commit, raises a
    /// typed finalization failure that leaves the record resumable.
    /// </summary>
    public static RecoveryFinalization Run(
        ConversionSnapshot snapshot,
        PartPlan plan,
        string booksParent,
        ConversionRecoveryLedger recovery)
    {
        string folderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        string bookDirectory = Path.Combine(booksParent, folderName);
        // The state recorded before this attempt, which names the metadata this conversion itself
        // wrote earlier. A re-encoded part changes the rebuilt bytes, so that hash is what tells
        // the conversion's own stale copy from a foreign file.
        string? previousContentSha256 = recovery.Finalization?.ContentSha256;
        IReadOnlyList<RecoveryPart> parts = recovery.Parts;
        foreach (RecoveryPart part in parts)
        {
            string path = Path.Combine(bookDirectory, part.FileName);
            if (MatchesRecordedPart(path, part))
                continue;
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                $"The exported part '{part.FileName}' is missing or changed, so finalization cannot confirm the exported book. "
                + "The conversion stays unfinished with finalization pending; Resume exports the part again.",
                chapterSpineIndex: part.SpineIndex,
                partFileName: part.FileName);
        }

        byte[] metadata = ConversionJson.SerializeToUtf8(ExportedBookMetadata.Build(snapshot, plan, parts));
        string contentSha256 = AtomicFile.Sha256Hex(metadata);
        string folderRelative = BookOutput.RelativeAudioMetadataPath(folderName);
        string parentRelative = BookOutput.RelativeParentMetadataPath(folderName);

        string audioPath = BookOutput.AudioMetadataPath(booksParent, folderName);
        string parentPath = BookOutput.ParentMetadataPath(booksParent, folderName);
        (CopyInspection audioInspection, string? audioFailure) = InspectCopy(audioPath, metadata, previousContentSha256);
        (CopyInspection parentInspection, string? parentFailure) = InspectCopy(parentPath, metadata, previousContentSha256);
        bool audioCommitted = audioInspection == CopyInspection.Committed;
        bool parentCommitted = parentInspection == CopyInspection.Committed;

        // Each record carries the flags known when it is written. A crash between a successful
        // copy write and its record leaves that copy unrecorded, so a resume re-inspects both
        // copies on disk instead of trusting these flags.
        recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        if (audioInspection is CopyInspection.Missing or CopyInspection.OwnStale)
        {
            (audioCommitted, audioFailure) = WriteCopy(
                audioPath, metadata, overwrite: audioInspection == CopyInspection.OwnStale);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }
        if (parentInspection is CopyInspection.Missing or CopyInspection.OwnStale)
        {
            (parentCommitted, parentFailure) = WriteCopy(
                parentPath, metadata, overwrite: parentInspection == CopyInspection.OwnStale);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }

        var failures = new List<string>(2);
        if (audioFailure is not null)
            failures.Add($"The metadata copy beside the audio was not committed: {audioFailure}");
        if (parentFailure is not null)
            failures.Add($"The metadata copy above the book folder was not committed: {parentFailure}");
        if (failures.Count > 0)
        {
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                string.Join(" ", failures)
                + " The conversion stays unfinished with finalization pending; Resume writes the missing copy.");
        }
        return BuildState(audioCommitted, parentCommitted);

        // Until both copies hold the rebuilt bytes, an intermediate record keeps the content hash of
        // the earlier attempt: a crash then still lets the next resume recognize the older copy as
        // its own instead of mistaking it for a foreign file. The completed record carries the new
        // hash, which is the bytes both copies hold.
        RecoveryFinalization BuildState(bool audioCopyCommitted, bool parentCommitted) =>
            new(
                folderRelative,
                parentRelative,
                audioCopyCommitted && parentCommitted ? contentSha256 : previousContentSha256 ?? contentSha256,
                audioCopyCommitted,
                parentCommitted,
                audioCopyCommitted && parentCommitted,
                CleanupPending: true);
    }

    private static bool MatchesRecordedPart(string path, RecoveryPart part)
    {
        try
        {
            return File.Exists(path)
                && string.Equals(
                    AtomicFile.Sha256HexOfFile(path), part.ContentSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reports one metadata copy's pre-existing state without touching it. An absent file is
    /// missing and carries no failure; identical bytes are committed. Different bytes are this
    /// conversion's own stale copy when their sha256 is the content hash the recovery record holds
    /// from an earlier attempt — that copy is not committed but may be overwritten atomically — and
    /// a foreign failure otherwise, because foreign metadata is never overwritten.
    /// </summary>
    private static (CopyInspection State, string? Failure) InspectCopy(
        string path, byte[] bytes, string? previousContentSha256)
    {
        try
        {
            if (!File.Exists(path))
                return (CopyInspection.Missing, null);
            if (File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return (CopyInspection.Committed, null);
            if (previousContentSha256 is not null
                && string.Equals(
                    AtomicFile.Sha256HexOfFile(path), previousContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                return (CopyInspection.OwnStale, null);
            }
            return (CopyInspection.Foreign,
                $"'{path}' already exists with different metadata, and existing metadata is never overwritten.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (CopyInspection.Foreign, $"'{path}' could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes one metadata copy. A missing copy is created without replacing anything that
    /// appeared in between; this conversion's own stale copy is replaced atomically.
    /// </summary>
    private static (bool Committed, string? Failure) WriteCopy(string path, byte[] bytes, bool overwrite)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllBytesAtomic(path, bytes, overwrite);
            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"'{path}' could not be written: {ex.Message}");
        }
    }

    /// <summary>What an existing metadata copy is, as far as this conversion can tell.</summary>
    private enum CopyInspection
    {
        /// <summary>No file at the path.</summary>
        Missing,

        /// <summary>The file holds exactly the rebuilt metadata.</summary>
        Committed,

        /// <summary>The file holds this conversion's earlier metadata and may be replaced.</summary>
        OwnStale,

        /// <summary>The file holds metadata this conversion did not write; it is never replaced.</summary>
        Foreign,
    }
}
