using System.Runtime.ExceptionServices;
using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Speech;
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
    ConversionWorkTree Tree,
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
    ConversionWorkTree Tree,
    string ConversionId,
    string BookStem,
    string BookFileName,
    int CommittedChunks,
    int TotalChunks,
    ConversionFinalizeState FinalizeState,
    string? CleanupProblem,
    ConversionRecoveryRecord? Pair,
    DateTime LastWriteUtc)
{
    /// <summary>
    /// The launch-screen projection of this record: the offer names what the screen shows, while
    /// the record itself keeps the work tree and snapshot pair the resume path needs.
    /// </summary>
    internal ConversionRecoveryOffer Offer => new(
        ConversionId,
        BookFileName,
        BookStem,
        CommittedChunks,
        TotalChunks,
        FinalizeState,
        CleanupProblem);
}

/// <summary>
/// A finalization marker read without its snapshot: recovery.json alone, validated as this
/// conversion's own completed finalization under its own work-root leaf. The snapshot is gone, so
/// nothing but cleanup can be offered for it.
/// </summary>
internal sealed record ConversionCleanupMarker(
    string ConversionId, RecoveryDocument Recovery, ConversionWorkTree Tree);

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
    internal const int RecoverySchemaVersion = 1;

    /// <summary>
    /// Loads one work tree's pair, or null when the pair is absent, unreadable, or invalid. A
    /// phase outside synthesis, export, and finalization is invalid, a finalization phase without
    /// its finalization state is invalid, and a finalization state that contradicts itself, does
    /// not keep cleanup pending, or contradicts the frozen identity is invalid. A recovery file
    /// that parses but disagrees is distrusted outright and never salvaged; a recovery file that
    /// is missing or torn (an OS freeze mid-rewrite leaves a correctly-sized zero-filled file)
    /// is rebuilt from the per-chunk records the commits wrote before their recovery entries,
    /// so the committed audio is offered again instead of silently dropped.
    /// </summary>
    public static ConversionRecoveryRecord? TryLoad(ConversionWorkTree tree)
    {
        string fullRoot = tree.Root;
        string snapshotPath = tree.Snapshot;
        string recoveryPath = tree.Recovery;
        if (!File.Exists(snapshotPath))
            return null;

        ConversionSnapshot? snapshot;
        byte[] snapshotBytes;
        try
        {
            snapshotBytes = File.ReadAllBytes(snapshotPath);
            snapshot = JsonSerializer.Deserialize<ConversionSnapshot>(snapshotBytes, ConversionJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        if (snapshot is null)
            return null;
        string folderName = Path.GetFileName(fullRoot);
        if (snapshot.SchemaVersion != ConversionSnapshot.CurrentSchemaVersion
            || string.IsNullOrEmpty(snapshot.ConversionId)
            || !string.Equals(folderName, snapshot.ConversionId, StringComparison.Ordinal))
        {
            return null;
        }

        RecoveryDocument? recovery = null;
        bool recoveryUnreadable = false;
        if (File.Exists(recoveryPath))
        {
            try
            {
                recovery = JsonSerializer.Deserialize<RecoveryDocument>(
                    File.ReadAllBytes(recoveryPath), ConversionJson.Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                recoveryUnreadable = true;
            }

            if (recovery is null && !recoveryUnreadable)
                return null;
        }
        else
        {
            recoveryUnreadable = true;
        }

        // A checkpoint written before the planner refused unspeakable chunks can carry one, and
        // no provider synthesizes it. It never has committed audio, so removing it from the frozen
        // view lets the resume finish; the part plan is rebuilt over the remaining chunks, and the
        // snapshot file itself is never rewritten.
        snapshot = snapshot with
        {
            Chunks = [.. snapshot.Chunks.Where(chunk => SynthesisChunkPlanner.IsSpeakable(chunk.Text))],
        };
        string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
        if (recovery is not null)
        {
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
                    && RecoveryIdentity.IsValidFinalization(bookFolder, recordedFinalization);
            }
            if (recovery.SchemaVersion != RecoverySchemaVersion
                || !string.Equals(recovery.ConversionId, snapshot.ConversionId, StringComparison.Ordinal)
                || !RecoveryIdentity.IsValidPhase(recovery.Phase)
                || finalizing != (recovery.Finalization is not null)
                || !validFinalization
                || !string.Equals(recovery.SnapshotSha256, snapshotSha256, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return new ConversionRecoveryRecord(snapshot, recovery, tree, snapshotSha256);
        }

        return SalvageFromChunkRecords(tree, snapshot, snapshotSha256);
    }

    /// <summary>
    /// Rebuilds the recovery document from the per-chunk records when recovery.json itself is
    /// missing or torn: every commit writes its chunk record before its recovery entry, so the
    /// records are a complete journal of the committed chunks. Only records that name this
    /// conversion and match a frozen chunk are kept, in chunk index order; the resume
    /// re-validates each entry's audio against the snapshot before reusing it, and rewrites a
    /// clean recovery file. Export and finalization progress lived only in the lost document, so
    /// the salvaged record restarts at the synthesis phase and re-exports. Null when no usable
    /// record survived, which keeps a pre-commit tree unoffered exactly as before.
    /// </summary>
    private static ConversionRecoveryRecord? SalvageFromChunkRecords(
        ConversionWorkTree tree, ConversionSnapshot snapshot, string snapshotSha256)
    {
        Dictionary<int, SynthesisChunk> chunksByIndex;
        try
        {
            chunksByIndex = snapshot.Chunks.ToDictionary(chunk => chunk.Index);
        }
        catch (ArgumentException)
        {
            return null;
        }

        string[] recordPaths;
        try
        {
            if (!Directory.Exists(tree.Native))
                return null;
            recordPaths = Directory.GetFiles(tree.Native, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        Array.Sort(recordPaths, StringComparer.Ordinal);
        var entries = new List<RecoveryChunk>();
        var seen = new HashSet<int>();
        foreach (string recordPath in recordPaths)
        {
            ChunkRecordDocument? document;
            try
            {
                document = JsonSerializer.Deserialize<ChunkRecordDocument>(
                    File.ReadAllBytes(recordPath), ConversionJson.Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }

            if (document is null
                || document.SchemaVersion != RecoverySchemaVersion
                || !string.Equals(document.ConversionId, snapshot.ConversionId, StringComparison.Ordinal))
            {
                continue;
            }

            RecoveryChunk entry = document.Chunk;
            if (!chunksByIndex.TryGetValue(entry.ChunkIndex, out SynthesisChunk? snapshotChunk)
                || !string.Equals(snapshotChunk.ChunkId, entry.ChunkId, StringComparison.Ordinal)
                || !seen.Add(entry.ChunkIndex))
            {
                continue;
            }

            entries.Add(entry);
        }

        if (entries.Count == 0)
            return null;
        var recovery = new RecoveryDocument(
            RecoverySchemaVersion,
            snapshot.ConversionId,
            snapshotSha256,
            ConversionRecoveryLedger.TtsPhase,
            Failure: null,
            entries.OrderBy(entry => entry.ChunkIndex).ToArray());
        return new ConversionRecoveryRecord(snapshot, recovery, tree, snapshotSha256);
    }

    /// <summary>
    /// Reads one work root's retained finalization marker, or null when recovery.json is absent,
    /// unreadable, or not this conversion's own completed finalization. A marker is valid exactly
    /// when the document parses with the current schema, its conversion id is the work-root leaf,
    /// the phase is finalization, and the finalization record contradicts neither itself nor the
    /// canonical metadata paths derived from the leaf — all without a snapshot to compare against.
    /// </summary>
    public static ConversionCleanupMarker? TryLoadCleanupMarker(ConversionWorkTree tree)
    {
        string fullRoot = tree.Root;
        string recoveryPath = tree.Recovery;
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
            || RecoveryIdentity.MarkerFolder(finalization, recovery.ConversionId) is not { } bookFolder
            || !RecoveryIdentity.IsValidFinalization(bookFolder, finalization))
        {
            return null;
        }
        return new ConversionCleanupMarker(recovery.ConversionId, recovery, tree);
    }

    /// <summary>
    /// Validates every claimed committed chunk against the frozen snapshot and repairs the native
    /// area in place. The claims are the recovery document's entries plus any valid per-chunk
    /// record the recovery document does not name yet, because a crash between chunk commits and
    /// the next recovery flush leaves the record as the durable journal. A claimed chunk with an
    /// unknown index or id, or one whose audio the frozen committed-audio decision does not
    /// accept, is deleted and returned as missing work. A conflict with the frozen audio identity
    /// stops the resume with a mismatch, because reusing or regenerating under a different audio
    /// identity would mix the conversion. Valid chunks keep their per-chunk record unchanged when
    /// its bytes already match, and otherwise get it rewritten from the recovery entry. File
    /// measurement and hashing run with bounded parallelism; deletions, conflicts, and record
    /// rewrites apply in chunk index order so the first failure stays deterministic.
    /// </summary>
    public static RecoveryValidation ValidateAndRepair(
        ConversionRecoveryRecord record, SynthesisIdentity identity)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        Dictionary<int, SynthesisChunk> chunksByIndex;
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

        IReadOnlyList<RecoveryChunk> claimed = MergeChunkEntries(record, chunksByIndex);
        var plans = new List<ChunkPlan>(claimed.Count);
        var seen = new HashSet<int>();
        foreach (RecoveryChunk entry in claimed)
        {
            if (!chunksByIndex.TryGetValue(entry.ChunkIndex, out SynthesisChunk? snapshotChunk)
                || !string.Equals(snapshotChunk.ChunkId, entry.ChunkId, StringComparison.Ordinal))
            {
                plans.Add(new ChunkPlan(entry, null, null, null, null, null, Delete: true, Failure: null));
                continue;
            }
            // A duplicated index keeps its first entry; deleting the shared files here would
            // invalidate the entry that was just accepted.
            if (!seen.Add(entry.ChunkIndex))
                continue;

            if (!assignments.TryGetValue(snapshotChunk.Role, out SnapshotAssignment? assignment))
            {
                plans.Add(new ChunkPlan(
                    entry,
                    snapshotChunk,
                    null,
                    null,
                    null,
                    null,
                    Delete: false,
                    new ConversionFailedException(
                        ConversionStage.Checkpoint,
                        $"The frozen checkpoint has no voice assignment for {snapshotChunk.Role}, so {snapshotChunk.ChunkId} cannot be validated. Restore the original inputs or discard the unfinished conversion.",
                        snapshotChunk.Index,
                        snapshotChunk.ChunkId,
                        snapshotChunk.Role)));
                continue;
            }

            try
            {
                // The entry names the voice that wrote its audio: the role's assigned voice, or the
                // reserved offline voice the role switched to when the assigned one failed. Both are
                // frozen in the checkpoint, so the decision validates the claim against either, and
                // anything else is a genuine identity conflict.
                VoiceReference assigned = new(assignment.Provider, assignment.VoiceId);
                VoiceReference? fallback = assignment.Fallback;
                SynthesisProviderIdentity assignedSection =
                    FrozenSection(snapshot, identity, snapshotChunk, assigned.Provider);
                SynthesisProviderIdentity? fallbackSection = fallback is null
                    ? null
                    : FrozenSection(snapshot, identity, snapshotChunk, fallback.Provider);
                VoiceReference claimedVoice = new(entry.Provider, entry.VoiceId);
                var expectation = new CommittedAudioExpectation(
                    snapshotChunk.ChunkId,
                    snapshotChunk.TextSha256,
                    assigned,
                    assignedSection,
                    fallback,
                    fallbackSection);
                var claim = new CommittedAudioClaim(
                    claimedVoice,
                    entry.Profile,
                    entry.RuntimeRevision,
                    entry.DurationSeconds,
                    Recorded: true,
                    RecordedFormat: entry.Format,
                    InputFingerprint: entry.InputFingerprint,
                    RelativeNativePath: entry.RelativeNativePath,
                    ContentSha256: entry.ContentSha256);
                // The claimed voice decides which frozen container its file must sit in, so a chunk the
                // role voiced with its fallback is looked for at the path that section describes. An
                // unresolved voice is a conflict that Verify returns before it reads the file, so the
                // assigned section supplies the harmless candidate path.
                SynthesisProviderIdentity? voiceSection =
                    CommittedAudio.ResolveSection(expectation, claimedVoice);
                string audioPath = record.Tree.NativeAudio(
                    snapshotChunk.ChunkId, (voiceSection ?? assignedSection).NativeFormat.Container);
                plans.Add(new ChunkPlan(
                    entry, snapshotChunk, expectation, claim, audioPath, claimedVoice, Delete: false, Failure: null));
            }
            catch (ConversionFailedException failure)
            {
                plans.Add(new ChunkPlan(entry, snapshotChunk, null, null, null, null, Delete: false, failure));
            }
        }

        var verdicts = new CommittedAudioVerdict?[plans.Count];
        var errors = new Exception?[plans.Count];
        Parallel.For(
            0,
            plans.Count,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)) },
            index =>
            {
                ChunkPlan plan = plans[index];
                if (plan.AudioPath is null)
                    return;
                try
                {
                    verdicts[index] = CommittedAudio.Verify(plan.AudioPath, plan.Expectation!, plan.Claim!);
                }
                catch (Exception ex)
                {
                    errors[index] = ex;
                }
            });

        var entries = new List<RecoveryChunk>();
        var committed = new List<CommittedChunk>();
        for (int index = 0; index < plans.Count; index++)
        {
            ChunkPlan plan = plans[index];
            if (plan.Failure is not null)
                throw plan.Failure;
            if (errors[index] is { } error)
                ExceptionDispatchInfo.Capture(error).Throw();
            if (plan.Delete)
            {
                record.Tree.DeleteRecordedFile(plan.Entry.RelativeNativePath);
                record.Tree.DeleteNativeAudio(plan.Entry.ChunkId);
                continue;
            }
            CommittedAudioVerdict verdict = verdicts[index]
                ?? throw new InvalidOperationException("A chunk plan without a failure was never verified.");
            SynthesisChunk snapshotChunk = plan.SnapshotChunk!;
            VoiceReference claimedVoice = plan.ClaimedVoice!;
            if (verdict is CommittedAudioVerdict.Conflict conflict)
            {
                throw new ConversionFailedException(
                    ConversionStage.Synthesis,
                    conflict.Reason,
                    snapshotChunk.Index,
                    snapshotChunk.ChunkId,
                    snapshotChunk.Role,
                    isMismatch: true);
            }
            if (verdict is not CommittedAudioVerdict.Accepted accepted)
            {
                record.Tree.DeleteRecordedFile(plan.Entry.RelativeNativePath);
                record.Tree.DeleteNativeAudio(plan.Entry.ChunkId);
                continue;
            }

            entries.Add(plan.Entry);
            committed.Add(new CommittedChunk(
                snapshotChunk,
                accepted.Facts.RelativeNativePath,
                accepted.Facts.ContentSha256,
                plan.Entry.DurationSeconds,
                claimedVoice));
            string recordPath = record.Tree.NativeRecord(snapshotChunk.ChunkId);
            byte[] recordBytes = ConversionJson.SerializeToUtf8(new ChunkRecordDocument(
                RecoverySchemaVersion, snapshot.ConversionId, plan.Entry));
            if (!FileBytesEqual(recordPath, recordBytes))
                AtomicFile.WriteAllBytesAtomic(recordPath, recordBytes, overwrite: true);
        }

        RemoveUnrecordedNativeFiles(record.Tree, entries);
        return new RecoveryValidation(entries, committed);
    }

    /// <summary>
    /// The recovery document's chunk claims plus any valid per-chunk record for a chunk it does
    /// not name, in chunk index order. A later commit's record file is the durable journal when a
    /// crash lands before the next recovery flush; an unreadable, foreign, or mismatched record is
    /// ignored and swept with the other unrecorded native files.
    /// </summary>
    private static IReadOnlyList<RecoveryChunk> MergeChunkEntries(
        ConversionRecoveryRecord record, Dictionary<int, SynthesisChunk> chunksByIndex)
    {
        var entries = new List<RecoveryChunk>(record.Recovery.Chunks);
        if (Directory.Exists(record.Tree.Native))
        {
            string[] recordPaths;
            try
            {
                recordPaths = Directory.GetFiles(record.Tree.Native, "*.json", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                recordPaths = [];
            }
            Array.Sort(recordPaths, StringComparer.Ordinal);
            var listed = new HashSet<int>(entries.Select(entry => entry.ChunkIndex));
            foreach (string recordPath in recordPaths)
            {
                ChunkRecordDocument? document;
                try
                {
                    document = JsonSerializer.Deserialize<ChunkRecordDocument>(
                        File.ReadAllBytes(recordPath), ConversionJson.Options);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    continue;
                }
                if (document is null
                    || document.SchemaVersion != RecoverySchemaVersion
                    || !string.Equals(document.ConversionId, record.Snapshot.ConversionId, StringComparison.Ordinal))
                {
                    continue;
                }
                RecoveryChunk entry = document.Chunk;
                if (!chunksByIndex.TryGetValue(entry.ChunkIndex, out SynthesisChunk? snapshotChunk)
                    || !string.Equals(snapshotChunk.ChunkId, entry.ChunkId, StringComparison.Ordinal)
                    || !listed.Add(entry.ChunkIndex))
                {
                    continue;
                }
                entries.Add(entry);
            }
        }
        return [.. entries.OrderBy(entry => entry.ChunkIndex)];
    }

    private static bool FileBytesEqual(string path, byte[] bytes)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record ChunkPlan(
        RecoveryChunk Entry,
        SynthesisChunk? SnapshotChunk,
        CommittedAudioExpectation? Expectation,
        CommittedAudioClaim? Claim,
        string? AudioPath,
        VoiceReference? ClaimedVoice,
        bool Delete,
        ConversionFailedException? Failure);

    /// <summary>
    /// One provider's frozen synthesis section, as the run's identity types it, or a checkpoint
    /// failure when the snapshot records no section for that provider. The section is the only
    /// format fact, so a chunk whose provider has none cannot be validated at all.
    /// </summary>
    private static SynthesisProviderIdentity FrozenSection(
        ConversionSnapshot snapshot, SynthesisIdentity identity, SynthesisChunk chunk, string providerId)
    {
        if (snapshot.Synthesis.Section(providerId) is null || identity.TrySection(providerId) is not { } section)
        {
            throw new ConversionFailedException(
                ConversionStage.Checkpoint,
                $"The frozen checkpoint has no synthesis section for the provider '{providerId}' of {chunk.ChunkId}. Restore the original inputs or discard the unfinished conversion.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role);
        }
        return section;
    }

    /// <summary>
    /// Deletes every audio and record in the native area that no validated entry claims, plus every
    /// leftover temporary in the tree. The work tree owns the layout and the confined delete; this
    /// class owns the sweep.
    /// </summary>
    private static void RemoveUnrecordedNativeFiles(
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

    private static void RemoveTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (string file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories))
            AtomicFile.DeleteQuietly(file);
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
            record.Tree.Recovery,
            record.Snapshot.ConversionId,
            record.SnapshotSha256,
            entries,
            parts,
            record.Recovery.Phase,
            record.Recovery.Finalization).Write();
    }

    /// <summary>
    /// Rebuilds the import view of a recovered conversion from its snapshot. Chapter texts stay
    /// empty because the frozen text stream, not the source documents, drives synthesis; the
    /// Calibre chapter order, title, and inclusion choice survive.
    /// </summary>
    public static ImportResult RestoreImport(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        Chapter[] chapters = snapshot.Chapters
            .Select(chapter =>
            {
                var restored = new Chapter(chapter.SpineIndex, "", chapter.Title);
                restored.SetIncluded(chapter.Included);
                return restored;
            })
            .ToArray();
        return new ImportResult(
            snapshot.ConversionId,
            snapshot.Book.SourceFileName,
            snapshot.Book.BookStem,
            record.Tree,
            chapters,
            snapshot.Book.SourceSha256);
    }
}
