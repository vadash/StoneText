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
/// One offered piece of unfinished conversion work: the full snapshot plus recovery pair, or —
/// when a crash removed the rest of the tree first — only the retained finalization marker. A
/// cleanup-only entry carries no snapshot, so it can only be cleaned up or discarded.
/// </summary>
internal sealed record UnfinishedConversion(
    string WorkRoot,
    string ConversionId,
    string BookStem,
    string BookFileName,
    int CommittedChunks,
    int TotalChunks,
    ConversionFinalizeState FinalizeState,
    string? CleanupProblem,
    ConversionRecoveryRecord? Pair,
    DateTime LastWriteUtc);

/// <summary>
/// A finalization marker read without its snapshot: recovery.json alone, validated as this
/// conversion's own completed finalization under its own work-root leaf. The snapshot is gone, so
/// nothing but cleanup can be offered for it.
/// </summary>
internal sealed record ConversionCleanupMarker(
    string ConversionId, RecoveryDocument Recovery, string WorkRoot);

/// <summary>
/// Discovery, validation, and repair of unfinished conversions under the workspace's work parent,
/// and the reader that proves a work root is one conversion's own. A pair is valid only when both
/// files parse, both are the current schema, the folder name, snapshot id, recovery id, phase, and
/// recorded snapshot hash all agree. The phase is one of synthesis, export, or finalization, and a
/// finalization phase carries its finalization state. Validation trusts no file merely because it
/// exists: audio must still match the frozen input fingerprint, the committed content hash, the
/// native profile, and the recorded duration, or it is deleted and synthesized again. A retained
/// finalization marker alone is valid when its recorded metadata paths are the canonical pair for
/// this conversion id, so a crash that removed the snapshot first still leaves cleanup offered.
/// Deletion of an offered work tree belongs to <see cref="ConversionCleanup"/>.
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
        bool validFinalization = true;
        if (recovery.Finalization is { } recordedFinalization)
        {
            string? bookFolder;
            try
            {
                bookFolder = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
            }
            catch (InvalidOperationException)
            {
                bookFolder = null;
            }
            validFinalization = bookFolder is not null
                && IsValidFinalization(bookFolder, recordedFinalization);
        }
        if (snapshot.SchemaVersion != ConversionSnapshot.CurrentSchemaVersion
            || recovery.SchemaVersion != RecoverySchemaVersion
            || string.IsNullOrEmpty(snapshot.ConversionId)
            || !string.Equals(folderName, snapshot.ConversionId, StringComparison.Ordinal)
            || !string.Equals(recovery.ConversionId, snapshot.ConversionId, StringComparison.Ordinal)
            || !IsValidPhase(recovery.Phase)
            || finalizing != (recovery.Finalization is not null)
            || !validFinalization)
        {
            return null;
        }

        string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
        if (!string.Equals(recovery.SnapshotSha256, snapshotSha256, StringComparison.OrdinalIgnoreCase))
            return null;
        return new ConversionRecoveryRecord(snapshot, recovery, fullRoot, snapshotSha256);
    }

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
                if (TryLoad(candidate) is { } record)
                {
                    entries.Add(new UnfinishedConversion(
                        record.WorkRoot,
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
                        LastWriteUtc(record.WorkRoot)));
                }
                else if (TryLoadCleanupMarker(candidate) is { } marker)
                {
                    // The snapshot is gone, so neither the book's name nor a chunk or part count is
                    // known any more; the offer carries only the conversion identity.
                    entries.Add(new UnfinishedConversion(
                        marker.WorkRoot,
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
                        LastWriteUtc(marker.WorkRoot)));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return entries;
        }

        return entries
            .OrderByDescending(entry => entry.LastWriteUtc)
            .ThenByDescending(entry => entry.ConversionId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Reads one work root's retained finalization marker, or null when recovery.json is absent,
    /// unreadable, or not this conversion's own completed finalization. A marker is valid exactly
    /// when the document parses with the current schema, its conversion id is the work-root leaf,
    /// the phase is finalization, and the finalization record contradicts neither itself nor the
    /// canonical metadata paths derived from the leaf — all without a snapshot to compare against.
    /// </summary>
    public static ConversionCleanupMarker? TryLoadCleanupMarker(string workRoot)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workRoot));
        string recoveryPath = ConversionWorkspace.RecoveryPath(fullRoot);
        if (!File.Exists(recoveryPath))
            return null;

        RecoveryDocument? recovery;
        try
        {
            recovery = JsonSerializer.Deserialize<RecoveryDocument>(
                File.ReadAllBytes(recoveryPath), ConversionJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        if (recovery is null || recovery.SchemaVersion != RecoverySchemaVersion)
            return null;
        string folderName = Path.GetFileName(fullRoot);
        if (string.IsNullOrEmpty(recovery.ConversionId)
            || !string.Equals(folderName, recovery.ConversionId, StringComparison.Ordinal)
            || !string.Equals(recovery.Phase, ConversionRecoveryLedger.FinalizePhase, StringComparison.Ordinal)
            || recovery.Finalization is not { } finalization
            || !finalization.FinalizeComplete
            || MarkerFolder(finalization, recovery.ConversionId) is not { } bookFolder
            || !IsValidFinalization(bookFolder, finalization))
        {
            return null;
        }
        return new ConversionCleanupMarker(recovery.ConversionId, recovery, fullRoot);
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
    /// cleanup is still recorded as pending, and the recorded paths are the canonical ones derived
    /// from the book folder. The pair path and the marker path share this one check; the pair
    /// passes the folder derived from the snapshot's stem and id, the marker the folder its own
    /// recorded paths must canonically name. A pair may still be finalize-pending, so requiring
    /// both copies here belongs to the marker reader alone.
    /// </summary>
    private static bool IsValidFinalization(string folderName, RecoveryFinalization finalization)
    {
        if (string.IsNullOrEmpty(finalization.ContentSha256)
            || !finalization.CleanupPending
            || finalization.FinalizeComplete != (finalization.AudioCopyCommitted && finalization.ParentCopyCommitted))
        {
            return false;
        }

        return string.Equals(
                NormalizeRelative(finalization.AudioMetadataPath),
                BookOutput.RelativeAudioMetadataPath(folderName),
                StringComparison.Ordinal)
            && string.Equals(
                NormalizeRelative(finalization.ParentMetadataPath),
                BookOutput.RelativeParentMetadataPath(folderName),
                StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads the one book folder a marker's two recorded metadata paths agree on, or null when
    /// either path escapes the DATA root, is not the canonical shape for that folder, or names a
    /// folder that the conversion id does not own. Without a snapshot this is the whole identity
    /// proof, so an unowned folder is refused rather than cleaned.
    /// </summary>
    private static string? MarkerFolder(RecoveryFinalization finalization, string conversionId)
    {
        string? audio = NormalizeRelative(finalization.AudioMetadataPath);
        string? parent = NormalizeRelative(finalization.ParentMetadataPath);
        if (audio is null || parent is null
            || !audio.StartsWith(BookOutput.RootFolderName + "/", StringComparison.Ordinal))
        {
            return null;
        }

        string[] audioSegments = audio.Split('/');
        if (audioSegments.Length != 3)
            return null;
        string folderName = audioSegments[1];
        if (!string.Equals(audio, BookOutput.RelativeAudioMetadataPath(folderName), StringComparison.Ordinal)
            || !string.Equals(parent, BookOutput.RelativeParentMetadataPath(folderName), StringComparison.Ordinal))
        {
            return null;
        }

        string suffix = "--" + conversionId;
        if (!folderName.EndsWith(suffix, StringComparison.Ordinal) || folderName.Length == suffix.Length)
            return null;
        string stem = folderName[..^suffix.Length];
        try
        {
            return string.Equals(BookOutput.FolderName(stem, conversionId), folderName, StringComparison.Ordinal)
                ? folderName
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A record path stays usable only when it is relative, contains no <c>..</c> segment, and
    /// uses the one <c>/</c> separator the record format is written with. Rooted and escaping
    /// paths are refused outright instead of being reinterpreted.
    /// </summary>
    private static string? NormalizeRelative(string path)
    {
        if (string.IsNullOrEmpty(path)
            || Path.IsPathRooted(path)
            || path.Split('/', '\\').Any(segment => segment == ".."))
        {
            return null;
        }
        return path.Replace('\\', '/');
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

    private static SynthesisChunk ToSynthesisChunk(SnapshotChunk chunk) =>
        new(chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256);

    private static DateTime LastWriteUtc(string workRoot)
    {
        try
        {
            return File.GetLastWriteTimeUtc(ConversionWorkspace.RecoveryPath(workRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }
}
