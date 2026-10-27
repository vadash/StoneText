using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Starting and resuming a conversion attempt: the checkpoint, the resume path, and the cleanup-only path.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Freezes the book, synthesizes the committed speech, exports the ready chapters' Opus
    /// parts, writes both exported metadata copies, and finally removes the conversion's owned
    /// work tree so the book is complete. The attempt plans the chunk stream, writes the
    /// checkpoint atomically, and only then starts bounded parallel synthesis; a chapter's export
    /// starts as soon as its last chunk commits, so synthesis for other chapters keeps running.
    /// Finalization commits the metadata only after every planned part is committed, and cleanup
    /// runs after it, uncancellable once started. A cancellation before the checkpoint lands
    /// leaves casting usable and writes nothing; from the moment the checkpoint lands the book is
    /// locked. Failures are typed and name their stage and chunk or part; a cleanup failure leaves
    /// the committed outputs intact and the conversion cleanup-pending. Cancellation is its own
    /// outcome. Both rethrow from here after the status is set.
    /// </summary>
    public async Task StartConversionAsync(CancellationToken cancellation, IProgress<ConversionProgress>? progress = null)
    {
        if (_conversionStarted || _workspace.IsConversionInFlight || HasUnfinishedConversion)
        {
            throw new InvalidOperationException(
                "A conversion already exists for this book; one conversion may run per imported book.");
        }
        ImportResult import = CurrentImport
            ?? throw new InvalidOperationException("Nothing to convert: import an EPUB first.");
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new InvalidOperationException("Nothing to convert: analyze the included chapters first.");
        // The checkpoint freezes one consistent cast: the roles, their assignments, and the
        // readiness that clears them come from a single read, so the frozen snapshot can never
        // pair a role list with an assignment or readiness answer from another state.
        CastSnapshot cast = ReadCastSnapshot();
        CastReadiness readiness = cast.Readiness;
        if (!readiness.Complete)
        {
            throw new InvalidOperationException(
                "The cast is not ready to convert: "
                + string.Join(" ", readiness.Problems.Select(problem => problem.Reason)));
        }
        IEdgeSpeechProvider provider = _edge
            ?? throw new InvalidOperationException("No speech provider is wired into the workflow for synthesis.");

        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            // A token cancelled before the checkpoint leaves no durable state at all, so the
            // conversion never starts and its stage stays null: cancellation is not a failure.
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(new ConversionProgress("chunking", 0, 0));
            SetConversionStage(ConversionStage.Chunking, effectiveConcurrency: 0, concurrencyCapped: false, completed: 0, total: 0);

            IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
                GetIncludedChapters(), analysis, EdgeProvider.ChunkLimitCharacters);
            cancellation.ThrowIfCancellationRequested();

            SynthesisIdentity identity = _identitySource();
            int effectiveConcurrency = Math.Min(_requestedConcurrency, identity.ProviderCapacity);
            bool concurrencyCapped = _requestedConcurrency > identity.ProviderCapacity;
            progress?.Report(new ConversionProgress("checkpoint", 0, chunks.Count));
            SetConversionStage(
                ConversionStage.Checkpoint, effectiveConcurrency, concurrencyCapped, completed: 0, total: chunks.Count);

            ConversionSnapshot snapshot = ConversionSnapshot.Create(
                import, analysis, chunks, readiness, cast.Roles,
                role => cast.StateOf(role)?.Assignment, CastingAccents, identity,
                _requestedConcurrency, effectiveConcurrency, concurrencyCapped, _outputPolicy);
            byte[] snapshotBytes = snapshot.Serialize();
            string snapshotPath = ConversionWorkspace.SnapshotPath(import.WorkRoot);
            try
            {
                AtomicFile.WriteAllBytesAtomic(snapshotPath, snapshotBytes, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The conversion checkpoint could not be written: {ex.Message}");
            }

            _snapshotPath = snapshotPath;
            string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
            _conversionStarted = true;
            try
            {
                ConversionRecoveryLedger.WriteInitial(
                    ConversionWorkspace.RecoveryPath(import.WorkRoot), import.ConversionId, snapshotSha256);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The unfinished-conversion record could not be written: {ex.Message}");
            }

            SetConversionStage(ConversionStage.Synthesis, effectiveConcurrency, concurrencyCapped, completed: 0, total: chunks.Count);
            progress?.Report(new ConversionProgress("synthesizing", 0, chunks.Count));

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: snapshot,
                WorkRoot: import.WorkRoot,
                SnapshotSha256: snapshotSha256,
                FrozenIdentity: identity,
                Chunks: chunks,
                SeededChunks: [],
                SeededEntries: [],
                SeededParts: [],
                SynthesisProvider: provider,
                EffectiveConcurrency: effectiveConcurrency,
                ConcurrencyCapped: concurrencyCapped,
                RunCancellation: runCancellation,
                Progress: progress,
                RecoveryPhase: null,
                Finalization: null)).ConfigureAwait(false);
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            SetConversionPhase(ConversionPhase.Cancelled, _conversionStatus.Stage, "cancelled", failure: null);
            throw;
        }
        finally
        {
            // Refresh before Dispose so ConversionSettled observers read the settled disk state.
            RefreshRecoveryOffers();
            // Dispose settles the run once and raises ConversionSettled after the status is final.
            scope.Dispose();
        }
    }

    /// <summary>
    /// Continues the newest valid unfinished conversion without the EPUB or an analysis run. A
    /// finalized conversion — every output and both metadata copies committed — is cleanup-only:
    /// the resume removes its remaining working data and completes the book without restoring the
    /// snapshot, validating chunks, refreshing the catalog, synthesizing, exporting, or
    /// finalizing. Otherwise the snapshot restores the book, cast, accents, naming, and conversion
    /// identity; committed audio is reused only after validation against that frozen identity, and
    /// only the missing chunks are synthesized. Changed requested concurrency is honored within the
    /// current provider capacity while the audio identity and the frozen output policy stay the
    /// snapshot's. Already-recorded parts are re-validated and reused; missing or incomplete
    /// parts are exported again, both metadata copies are written (or confirmed), and the work
    /// tree is then removed. A catalog failure, an unusable assigned voice, or a changed audio
    /// identity stops visibly before any request and keeps the committed chunks. Cancellation
    /// keeps committed work and never commits a late result; a cancellation before cleanup starts
    /// leaves the offer in place.
    /// </summary>
    public async Task ResumeConversionAsync(
        CancellationToken cancellation, IProgress<ConversionProgress>? progress = null)
    {
        if (_workspace.IsConversionInFlight)
        {
            throw new InvalidOperationException(
                "A conversion run is already active; one conversion may run at a time.");
        }
        UnfinishedConversion offered = _unfinishedWork
            ?? throw new InvalidOperationException("No unfinished conversion is available to resume.");
        // A finalized conversion has every output and both metadata copies committed: only its
        // working data can still be removed. This covers a full pair and a marker-only survivor
        // alike, and never consults the provider, snapshot, catalog, encoder, or cast.
        if (offered.FinalizeState == ConversionFinalizeState.Finalized)
        {
            await ResumeCleanupOnlyAsync(offered, cancellation, progress).ConfigureAwait(false);
            return;
        }
        if (offered.Pair is null)
            throw new InvalidOperationException("No unfinished conversion is available to resume.");
        IEdgeSpeechProvider provider = _edge
            ?? throw new InvalidOperationException("No speech provider is wired into the workflow for synthesis.");

        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ConversionRecoveryRecord record = ConversionRecovery.TryLoad(offered.WorkRoot)
                ?? throw new InvalidOperationException(
                    "The unfinished conversion is no longer readable; it may have been discarded.");
            // Mark the book frozen before any fallible work, because the snapshot is the truth from
            // here on even when validation or the catalog stops the resume.
            _snapshotPath = ConversionWorkspace.SnapshotPath(record.WorkRoot);
            _conversionStarted = true;
            RestoreFromSnapshot(record);

            RecoveryValidation validation = ConversionRecovery.ValidateAndRepair(record);
            IReadOnlyList<RecoveryPart> recordedParts = record.Recovery.Parts ?? [];
            ConversionRecovery.WriteRecovery(record, validation.Entries, recordedParts);
            SynthesisChunk[] chunks = SnapshotChunks(record.Snapshot);
            var validIndices = validation.Entries.Select(entry => entry.ChunkIndex).ToHashSet();
            SynthesisChunk[] remaining = chunks
                .Where(chunk => !validIndices.Contains(chunk.Index))
                .ToArray();
            _conversionCompletedChunks = validation.Entries.Count;
            _conversionTotalChunks = chunks.Length;

            int providerCapacity = _edge is EdgeProvider edgeProvider
                ? edgeProvider.Describe().UsableConcurrency
                : Math.Min(_requestedConcurrency, EdgeProvider.MaxUsableConcurrency);
            SynthesisIdentity frozen = SnapshotIdentity(record.Snapshot, providerCapacity);
            bool needsSynthesis = remaining.Length > 0;
            int effectiveConcurrency;
            bool concurrencyCapped;
            if (needsSynthesis)
            {
                // The catalog is a blocking worker round-trip; keep it off the caller's thread so
                // the launch screen stays responsive while the offer is being resumed.
                CatalogRefreshResult refresh = await Task.Run(
                    () => RefreshCatalogCore(cancellation), cancellation).ConfigureAwait(false);
                if (refresh.Outcome != CatalogRefreshOutcome.Fresh)
                {
                    throw new ConversionFailedException(
                        ConversionStage.Synthesis,
                        "The voice catalog could not be refreshed before resuming: "
                        + (refresh.FailureMessage ?? "the service is unavailable")
                        + ". The committed audio and the saved cast stay as they are.",
                        remaining[0].Index,
                        remaining[0].ChunkId,
                        remaining[0].Role);
                }

                SynthesisIdentity current = _identitySource();
                if (current.AudioDifference(frozen) is { } difference)
                {
                    throw new ConversionFailedException(
                        ConversionStage.Synthesis,
                        $"The synthesis profile changed since this conversion started: {difference.Field} was "
                        + $"'{difference.Expected}', now '{difference.Actual}'. Restore the original inputs or "
                        + "discard the unfinished conversion.",
                        remaining[0].Index,
                        remaining[0].ChunkId,
                        remaining[0].Role,
                        isMismatch: true);
                }

                RequireUsableVoices(remaining);
                effectiveConcurrency = Math.Min(_requestedConcurrency, current.ProviderCapacity);
                concurrencyCapped = _requestedConcurrency > current.ProviderCapacity;
                SetConversionStage(
                    ConversionStage.Synthesis,
                    effectiveConcurrency,
                    concurrencyCapped,
                    validation.Entries.Count,
                    chunks.Length);
                progress?.Report(new ConversionProgress("synthesizing", validation.Entries.Count, chunks.Length));
            }
            else
            {
                // Every chunk is already committed: nothing will be synthesized, so resume needs
                // no network round-trip. The restored cast reads as unverified until a refresh,
                // and the missing-voice reason is established when speech is actually resumed.
                effectiveConcurrency = Math.Min(_requestedConcurrency, providerCapacity);
                concurrencyCapped = _requestedConcurrency > providerCapacity;
                // No synthesis runs, so no stage report carries these; the settled status must
                // still name the concurrency this resume would have used.
                _conversionEffectiveConcurrency = effectiveConcurrency;
                _conversionConcurrencyCapped = concurrencyCapped;
            }

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: record.Snapshot,
                WorkRoot: record.WorkRoot,
                SnapshotSha256: record.SnapshotSha256,
                FrozenIdentity: frozen,
                Chunks: chunks,
                SeededChunks: validation.Committed,
                SeededEntries: validation.Entries,
                SeededParts: recordedParts,
                SynthesisProvider: needsSynthesis ? provider : null,
                EffectiveConcurrency: effectiveConcurrency,
                ConcurrencyCapped: concurrencyCapped,
                RunCancellation: runCancellation,
                Progress: progress,
                RecoveryPhase: record.Recovery.Phase,
                Finalization: record.Recovery.Finalization)).ConfigureAwait(false);
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            SetConversionPhase(ConversionPhase.Cancelled, _conversionStatus.Stage, "cancelled", failure: null);
            throw;
        }
        finally
        {
            RefreshRecoveryOffers();
            scope.Dispose();
        }
    }

    /// <summary>
    /// Completes an already-finalized conversion by removing only its remaining owned working
    /// data. No snapshot is restored, no chunk or part is validated, and no catalog, synthesis,
    /// export, or finalization work runs — the committed audio and both metadata copies are never
    /// read or rewritten. Cancellation before any deletion leaves the phase and the offer
    /// untouched, and a failure names the cleanup stage while the offer stays in place.
    /// </summary>
    private async Task ResumeCleanupOnlyAsync(
        UnfinishedConversion work, CancellationToken cancellation, IProgress<ConversionProgress>? progress)
    {
        cancellation.ThrowIfCancellationRequested();
        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            _conversionStarted = true;
            _snapshotPath = work.Pair is null ? null : ConversionWorkspace.SnapshotPath(work.WorkRoot);
            _conversionCompletedChunks = work.CommittedChunks;
            _conversionTotalChunks = work.TotalChunks;
            // Finalization committed every planned part, so the recorded parts are both the
            // completed and the total count the settled line reports. A marker-only survivor kept
            // that record even though its snapshot is gone.
            int finalParts = work.Pair?.Recovery.Parts?.Count ?? 0;
            if (work.Pair is null && ConversionRecovery.TryLoadCleanupMarker(work.WorkRoot) is { } marker)
                finalParts = marker.Recovery.Parts?.Count ?? 0;
            _conversionCompletedParts = finalParts;
            _conversionTotalParts = finalParts;
            SetConversionPhase(ConversionPhase.Cleaning, ConversionStage.Cleanup, "cleaning", failure: null);
            progress?.Report(new ConversionProgress("cleaning", work.TotalChunks, work.TotalChunks));
            // The delete itself is never cancelled: a half-deleted tree only leaves residue the
            // next attempt has to remove anyway, and the committed outputs are already final.
            await Task.Run(() => ConversionCleanup.Run(work.WorkRoot, _workspace.WorkParent), CancellationToken.None)
                .ConfigureAwait(false);
            CompleteBook();
            progress?.Report(new ConversionProgress(
                "completed",
                _conversionStatus.CompletedChunks,
                _conversionStatus.TotalChunks,
                _conversionStatus.CompletedParts,
                _conversionStatus.TotalParts));
        }
        catch (ConversionCleanupException ex)
        {
            ConversionCleanup.RecordFailure(work.WorkRoot, ex.Message);
            var failure = new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            SetConversionFailure(failure);
            throw failure;
        }
        catch (OperationCanceledException)
        {
            // Nothing was deleted: keep the phase exactly as it was and leave the offer in place.
            throw;
        }
        finally
        {
            RefreshRecoveryOffers();
            scope.Dispose();
        }
    }
}
