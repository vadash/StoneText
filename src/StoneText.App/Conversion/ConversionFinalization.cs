using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The final part of a conversion: verify that every recorded part file is still the bytes the
/// export committed, build the exported metadata record once, and write the two metadata copies.
/// A copy is never overwritten: an existing file with different bytes is a visible failure that
/// leaves the file untouched. Each copy is attempted even when the other fails, and each outcome
/// is recorded in recovery.json so a resumed conversion writes only the missing copy. This phase
/// performs no cleanup, so a finalized conversion stays unfinished.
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
        (bool audioCommitted, string? audioFailure) = InspectCopy(audioPath, metadata);
        (bool parentCommitted, string? parentFailure) = InspectCopy(parentPath, metadata);

        // Each record carries the real state of both copies, so a crash between the writes never
        // claims a copy is uncommitted after it was committed.
        recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        if (!audioCommitted && audioFailure is null)
        {
            (audioCommitted, audioFailure) = WriteCopy(audioPath, metadata);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }
        if (!parentCommitted && parentFailure is null)
        {
            (parentCommitted, parentFailure) = WriteCopy(parentPath, metadata);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }
        if (audioCommitted && parentCommitted)
            recovery.RecordFinalization(BuildState(true, true));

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

        RecoveryFinalization BuildState(bool audioCopyCommitted, bool parentCommitted) =>
            new(
                folderRelative,
                parentRelative,
                contentSha256,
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
    /// missing and carries no failure; identical bytes are committed; different bytes are a
    /// failure, because existing metadata is never overwritten.
    /// </summary>
    private static (bool Committed, string? Failure) InspectCopy(string path, byte[] bytes)
    {
        try
        {
            if (!File.Exists(path))
                return (false, null);
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)
                ? (true, null)
                : (false, $"'{path}' already exists with different metadata, and existing metadata is never overwritten.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"'{path}' could not be read: {ex.Message}");
        }
    }

    /// <summary>Writes one missing metadata copy without replacing anything that appeared in between.</summary>
    private static (bool Committed, string? Failure) WriteCopy(string path, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllBytesAtomic(path, bytes, overwrite: false);
            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"'{path}' could not be written: {ex.Message}");
        }
    }
}
