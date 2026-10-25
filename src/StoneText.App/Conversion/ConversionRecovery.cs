using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// One valid unfinished conversion: the frozen snapshot, the recovery record claimed beside it,
/// the owned work root, and the SHA-256 of the snapshot bytes the record was written against.
/// </summary>
internal sealed record ConversionRecoveryRecord(
    ConversionSnapshot Snapshot,
    RecoveryDocument Recovery,
    string WorkRoot,
    string SnapshotSha256);

/// <summary>The validated reusable chunks of one recovery: the recovery entries and the matching
/// committed values in chunk index order.</summary>
internal sealed record RecoveryValidation(
    IReadOnlyList<RecoveryChunk> Entries,
    IReadOnlyList<CommittedChunk> Committed);

/// <summary>
/// Discovery, validation, repair, and discard of unfinished conversions under the workspace's
/// work parent. A pair is valid only when both files parse, both are the current schema, the
/// folder name, snapshot id, recovery id, phase, and recorded snapshot hash all agree. The phase
/// is one of synthesis, export, or finalization, and a finalization phase carries its finalization
/// state. Validation trusts no file merely because it exists: audio must still match the frozen
/// input fingerprint, the committed content hash, the native profile, and the recorded duration,
/// or it is deleted and synthesized again. Discard deletes exactly one direct child work tree after
/// re-validating the pair, and never follows a reparse point or a record path outside that tree.
/// </summary>
internal static class ConversionRecovery
{
    private const int RecoverySchemaVersion = 1;

    private const double DurationToleranceSeconds = 0.05;

    /// <summary>
    /// Loads one work tree's pair, or null when the pair is absent, unreadable, or invalid. A
    /// phase outside synthesis, export, and finalization is invalid, a finalization phase without
    /// its finalization state is invalid, and a finalization state that contradicts itself, does
    /// not keep cleanup pending, or contradicts the frozen identity is invalid.
    /// </summary>
    public static ConversionRecoveryRecord? TryLoad(string workRoot)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workRoot));
        string snapshotPath = ConversionWorkspace.SnapshotPath(fullRoot);
        string recoveryPath = ConversionWorkspace.RecoveryPath(fullRoot);
        if (!File.Exists(snapshotPath) || !File.Exists(recoveryPath))
            return null;

        ConversionSnapshot? snapshot;
        RecoveryDocument? recovery;
        byte[] snapshotBytes;
        try
        {
            snapshotBytes = File.ReadAllBytes(snapshotPath);
            snapshot = JsonSerializer.Deserialize<ConversionSnapshot>(snapshotBytes, ConversionJson.Options);
            recovery = JsonSerializer.Deserialize<RecoveryDocument>(
                File.ReadAllBytes(recoveryPath), ConversionJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        if (snapshot is null || recovery is null)
            return null;
        string folderName = Path.GetFileName(fullRoot);
        bool finalizing = string.Equals(
            recovery.Phase, ConversionRecoveryLedger.FinalizePhase, StringComparison.Ordinal);
        if (snapshot.SchemaVersion != ConversionSnapshot.CurrentSchemaVersion
            || recovery.SchemaVersion != RecoverySchemaVersion
            || string.IsNullOrEmpty(snapshot.ConversionId)
            || !string.Equals(folderName, snapshot.ConversionId, StringComparison.Ordinal)
            || !string.Equals(recovery.ConversionId, snapshot.ConversionId, StringComparison.Ordinal)
            || !IsValidPhase(recovery.Phase)
            || finalizing != (recovery.Finalization is not null)
            || (recovery.Finalization is { } finalization && !IsValidFinalization(snapshot, finalization)))
        {
            return null;
        }

        string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
        if (!string.Equals(recovery.SnapshotSha256, snapshotSha256, StringComparison.OrdinalIgnoreCase))
            return null;
        return new ConversionRecoveryRecord(snapshot, recovery, fullRoot, snapshotSha256);
    }

    /// <summary>
    /// Every valid unfinished conversion under the work parent, newest committed record first.
    /// Equal write times order by conversion id so discovery is deterministic. Invalid and orphan
    /// folders are ignored and never deleted.
    /// </summary>
    public static IReadOnlyList<ConversionRecoveryRecord> Discover(string workParent)
    {
        if (!Directory.Exists(workParent))
            return [];
        var records = new List<ConversionRecoveryRecord>();
        try
        {
            foreach (string candidate in Directory.EnumerateDirectories(workParent))
            {
                if (TryLoad(candidate) is { } record)
                    records.Add(record);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return records;
        }

        return records
            .OrderByDescending(record => LastWriteUtc(record))
            .ThenByDescending(record => record.Snapshot.ConversionId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Validates every claimed committed chunk against the frozen snapshot and repairs the native
    /// area in place. A claimed chunk with an unknown index or id, or one whose audio is missing,
    /// unreadable, the wrong profile, the wrong content hash, the wrong fingerprint, or of a
    /// duration that disagrees with the measurement, is deleted and returned as missing work.
    /// Provider, voice, profile, and runtime conflicts stop the resume with a mismatch, because
    /// reusing or regenerating under a different audio identity would mix the conversion. Valid
    /// chunks get their per-chunk record rewritten from the recovery entry.
    /// </summary>
    public static RecoveryValidation ValidateAndRepair(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        Dictionary<int, SnapshotChunk> chunksByIndex;
        Dictionary<string, SnapshotAssignment> assignments;
        try
        {
            chunksByIndex = snapshot.Chunks.ToDictionary(chunk => chunk.Index);
            assignments = snapshot.Assignments.ToDictionary(assignment => assignment.Role, StringComparer.Ordinal);
        }
        catch (ArgumentException ex)
        {
            throw new ConversionFailedException(
                ConversionStage.Checkpoint,
                "The frozen checkpoint is inconsistent: " + ex.Message
                + " Restore the original inputs or discard the unfinished conversion.");
        }

        var entries = new List<RecoveryChunk>();
        var committed = new List<CommittedChunk>();
        var seen = new HashSet<int>();

        foreach (RecoveryChunk entry in record.Recovery.Chunks.OrderBy(chunk => chunk.ChunkIndex))
        {
            if (!chunksByIndex.TryGetValue(entry.ChunkIndex, out SnapshotChunk? snapshotChunk)
                || !string.Equals(snapshotChunk.ChunkId, entry.ChunkId, StringComparison.Ordinal))
            {
                DeleteEntryFiles(record.WorkRoot, entry);
                continue;
            }
            // A duplicated index keeps its first entry; deleting the shared files here would
            // invalidate the entry that was just accepted.
            if (!seen.Add(entry.ChunkIndex))
                continue;

            if (!assignments.TryGetValue(snapshotChunk.Role, out SnapshotAssignment? assignment))
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint,
                    $"The frozen checkpoint has no voice assignment for {snapshotChunk.Role}, so {snapshotChunk.ChunkId} cannot be validated. Restore the original inputs or discard the unfinished conversion.",
                    snapshotChunk.Index,
                    snapshotChunk.ChunkId,
                    snapshotChunk.Role);
            }

            RequireSameIdentity("provider_id", snapshot.Synthesis.ProviderId, entry.Provider, snapshotChunk);
            RequireSameIdentity("voice_id", assignment.VoiceId, entry.VoiceId, snapshotChunk);
            RequireSameIdentity("output_profile", snapshot.Synthesis.Profile, entry.Profile, snapshotChunk);
            RequireSameIdentity("runtime_revision", snapshot.Synthesis.RuntimeRevision, entry.RuntimeRevision, snapshotChunk);

            string expectedFingerprint = ConversionRun.InputFingerprint(
                snapshot.Synthesis.ProviderId,
                assignment.VoiceId,
                snapshot.Synthesis.Profile,
                snapshot.Synthesis.RuntimeRevision,
                snapshotChunk.TextSha256);
            string expectedRelativePath = "native/" + snapshotChunk.ChunkId + ".mp3";
            string audioPath = ConversionWorkspace.NativeAudioPath(record.WorkRoot, snapshotChunk.ChunkId);
            if (!string.Equals(entry.InputFingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(entry.RelativeNativePath, expectedRelativePath, StringComparison.Ordinal)
                || !File.Exists(audioPath)
                || !AudioMatches(audioPath, entry))
            {
                DeleteEntryFiles(record.WorkRoot, entry);
                continue;
            }

            entries.Add(entry);
            committed.Add(new CommittedChunk(
                ToSynthesisChunk(snapshotChunk), expectedRelativePath, entry.ContentSha256, entry.DurationSeconds));
            AtomicFile.WriteAllBytesAtomic(
                ConversionWorkspace.NativeRecordPath(record.WorkRoot, snapshotChunk.ChunkId),
                ConversionJson.SerializeToUtf8(new ChunkRecordDocument(
                    RecoverySchemaVersion, snapshot.ConversionId, entry)),
                overwrite: true);
        }

        RemoveUnrecordedNativeFiles(record.WorkRoot, entries);
        return new RecoveryValidation(entries, committed);
    }

    /// <summary>
    /// Rewrites recovery.json with exactly the validated chunk entries, in chunk index order, the
    /// preserved part entries, the preserved phase and finalization state, and no failure
    /// recorded. The snapshot hash and conversion identity stay those of the pair; part reuse and
    /// re-validation belong to the export phase.
    /// </summary>
    public static void WriteRecovery(
        ConversionRecoveryRecord record,
        IReadOnlyList<RecoveryChunk> entries,
        IReadOnlyList<RecoveryPart> parts)
    {
        new ConversionRecoveryLedger(
            ConversionWorkspace.RecoveryPath(record.WorkRoot),
            record.Snapshot.ConversionId,
            record.SnapshotSha256,
            entries,
            parts,
            record.Recovery.Phase,
            record.Recovery.Finalization).Write();
    }

    private static bool IsValidPhase(string phase) =>
        string.Equals(phase, ConversionRecoveryLedger.TtsPhase, StringComparison.Ordinal)
        || string.Equals(phase, ConversionRecoveryLedger.ExportPhase, StringComparison.Ordinal)
        || string.Equals(phase, ConversionRecoveryLedger.FinalizePhase, StringComparison.Ordinal);

    /// <summary>
    /// A finalization record is trustworthy only when it agrees with itself and with the frozen
    /// identity: the completion flag follows from the two copy flags, the content hash is present,
    /// and the recorded paths are the canonical ones derived from the snapshot's stem and id.
    /// </summary>
    private static bool IsValidFinalization(ConversionSnapshot snapshot, RecoveryFinalization finalization)
    {
        if (string.IsNullOrEmpty(finalization.ContentSha256)
            || !finalization.CleanupPending
            || finalization.FinalizeComplete != (finalization.AudioCopyCommitted && finalization.ParentCopyCommitted))
        {
            return false;
        }

        string folderName;
        try
        {
            folderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return string.Equals(
                finalization.AudioMetadataPath,
                BookOutput.RelativeAudioMetadataPath(folderName),
                StringComparison.Ordinal)
            && string.Equals(
                finalization.ParentMetadataPath,
                BookOutput.RelativeParentMetadataPath(folderName),
                StringComparison.Ordinal);
    }

    /// <summary>
    /// Deletes one offered conversion's owned work tree after re-loading and re-validating its
    /// pair. Only a direct child of the work parent whose leaf is the conversion id may be
    /// touched, reparse points are refused, the four areas are deleted first, then the pair files,
    /// then the emptied root. Any failure leaves the pair in place and raises a
    /// <see cref="ConversionRecoveryException"/> that states the conversion still blocks a new book.
    /// </summary>
    public static void Discard(ConversionRecoveryRecord record, string workParent)
    {
        ConversionRecoveryRecord? current = TryLoad(record.WorkRoot);
        if (current is null
            || !string.Equals(current.Snapshot.ConversionId, record.Snapshot.ConversionId, StringComparison.Ordinal))
        {
            throw new ConversionRecoveryException(
                "The unfinished conversion is no longer readable, so it was not deleted; it remains and still blocks a new book. Reload and try again.");
        }

        string workRoot = Path.GetFullPath(current.WorkRoot);
        string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workParent));
        string leaf = Path.GetFileName(workRoot);
        if (!string.Equals(Path.GetDirectoryName(workRoot), parent, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(leaf, current.Snapshot.ConversionId, StringComparison.Ordinal))
        {
            throw new ConversionRecoveryException(
                "Refusing to discard: the work root is not this conversion's direct child of the work parent, "
                + $"so the unfinished conversion remains and still blocks a new book ({workRoot}).");
        }

        try
        {
            RequireNotReparsePoint(workRoot);
            foreach (string area in ConversionWorkspace.WorkAreas)
            {
                string areaPath = Path.Combine(workRoot, area);
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(areaPath)), workRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ConversionRecoveryException(
                        "Refusing to discard: an area resolves outside the conversion work root, "
                        + $"so the unfinished conversion remains and still blocks a new book ({areaPath}).");
                }
                if (!Directory.Exists(areaPath))
                    continue;
                RequireNotReparsePoint(areaPath);
                Directory.Delete(areaPath, recursive: true);
            }

            string snapshotPath = ConversionWorkspace.SnapshotPath(workRoot);
            string recoveryPath = ConversionWorkspace.RecoveryPath(workRoot);
            File.Delete(snapshotPath);
            File.Delete(recoveryPath);
            Directory.Delete(workRoot, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConversionRecoveryException(
                "The unfinished conversion remains and still blocks a new book; its working data could not be deleted: "
                + ex.Message,
                ex);
        }
    }

    /// <summary>
    /// Rebuilds the import view of a recovered conversion from its snapshot. Chapter texts stay
    /// empty because the frozen text stream, not the source documents, drives synthesis; the
    /// spine index, source href, title, and inclusion choice survive.
    /// </summary>
    public static ImportResult RestoreImport(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        Chapter[] chapters = snapshot.Chapters
            .Select(chapter => new Chapter(chapter.SpineIndex, chapter.SourceHref, "", chapter.Title)
            {
                Included = chapter.Included,
            })
            .ToArray();
        return new ImportResult(
            snapshot.ConversionId,
            snapshot.Book.SourceFileName,
            snapshot.Book.BookStem,
            record.WorkRoot,
            chapters,
            snapshot.Book.SourceSha256);
    }

    private static void RequireSameIdentity(
        string field, string expected, string actual, SnapshotChunk chunk)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
            return;
        throw new ConversionFailedException(
            ConversionStage.Synthesis,
            $"The committed audio for {chunk.ChunkId} was recorded with {field} '{actual}', but the frozen conversion uses '{expected}'. Restore the original inputs or discard the unfinished conversion.",
            chunk.Index,
            chunk.ChunkId,
            chunk.Role,
            isMismatch: true);
    }

    private static bool AudioMatches(string audioPath, RecoveryChunk entry)
    {
        NativeMp3Info? measured = NativeMp3Audio.TryMeasure(audioPath, out _);
        if (measured is null || measured.DurationSeconds <= 0)
            return false;
        if (Math.Abs(measured.DurationSeconds - entry.DurationSeconds) > DurationToleranceSeconds)
            return false;
        if (!string.Equals(entry.Format.Container, EdgeProvider.OutputContainer, StringComparison.Ordinal)
            || entry.Format.SampleRateHz != measured.SampleRateHz
            || entry.Format.Channels != measured.Channels
            || entry.Format.TargetBitrateBps != measured.BitrateBps)
        {
            return false;
        }
        return string.Equals(
            AtomicFile.Sha256HexOfFile(audioPath), entry.ContentSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void RemoveUnrecordedNativeFiles(string workRoot, IReadOnlyList<RecoveryChunk> entries)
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

    private static void RemoveTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (string file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories))
            AtomicFile.DeleteQuietly(file);
    }

    private static void DeleteEntryFiles(string workRoot, RecoveryChunk entry)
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
    private static void DeleteWithinWorkArea(string workRoot, string relativePath)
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

    private static void RequireNotReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ConversionRecoveryException(
                "Refusing to discard: the conversion work tree contains a reparse point, "
                + $"so the unfinished conversion remains and still blocks a new book ({path}).");
        }
    }

    private static SynthesisChunk ToSynthesisChunk(SnapshotChunk chunk) =>
        new(chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256);

    private static DateTime LastWriteUtc(ConversionRecoveryRecord record)
    {
        try
        {
            return File.GetLastWriteTimeUtc(ConversionWorkspace.RecoveryPath(record.WorkRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }
}
