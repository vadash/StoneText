using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.VoiceFix;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// The verdict of the one conversion start gate: allowed only when no problem remains, and the
/// joined problems are the refusal message a refused start throws. The workflow's start and the
/// viewmodel's Start command read this same answer, so the enabled button and the run agree.
/// </summary>
internal sealed record ConversionStart(bool Allowed, IReadOnlyList<string> Problems)
{
    /// <summary>Every refusal reason in gate order, space separated; empty when the start is allowed.</summary>
    public string Message => string.Join(" ", Problems);
}

/// <summary>Starting and resuming a conversion attempt: the checkpoint, the resume path, and the cleanup-only path.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// The distinct providers the frozen cast synthesizes with, in provider id order. A provider
    /// held by the registry but assigned no voice is not participating, so it gets no synthesis
    /// section and can neither block this conversion nor claim audio it never wrote. A reserved
    /// fallback voice counts as participating: its provider writes the audio of every chunk a role
    /// switches to it, and a commit needs the frozen section of the provider that wrote the file.
    /// Readiness already reserves those voices, so counting them here costs nothing, and this list
    /// stops depending on that readiness rule staying true.
    /// </summary>
    private static IReadOnlyCollection<string> ParticipatingProviders(CastSnapshot cast) =>
        [.. cast.RoleStates
            .SelectMany(state => new[] { state.Assignment?.Voice.Provider, state.Fallback?.Provider })
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(providerId => providerId, StringComparer.Ordinal)];

    /// <summary>
    /// The one decision that a conversion attempt may start, read by the workflow's start and the
    /// viewmodel's Start command, so the enabled button and the refused run cannot disagree. One
    /// snapshot supplies every book fact and the registry supplies the provider count. Problems are
    /// ordered as the user can clear them: the caller's own import or the book's freeze first, then
    /// the missing import, the analysis, the unsettled fix-up, the cast's readiness, and finally the
    /// provider. The readiness reason keeps its wording and its own problem order.
    /// </summary>
    internal ConversionStart StartGate(bool importing)
    {
        BookSnapshot book = ReadSnapshot();
        var problems = new List<string>();
        if (importing)
            problems.Add("An import is running; wait for it before starting a conversion.");
        if (BookSnapshot.LockNoticeFor(book.Lock) is { Length: > 0 } lockNotice)
            problems.Add(lockNotice);
        if (book.Import is null)
            problems.Add("Nothing to convert: import an EPUB first.");
        if (book.AnalysisInFlight)
            problems.Add("An analysis is running; wait for it before starting a conversion.");
        else if (book.Analysis is null)
            problems.Add("Nothing to convert: analyze the included chapters first.");
        // A mid-pass or aborted fix-up never lets the uncorrected rows reach the checkpoint: the
        // stage settles on a full pass or on Skip, and only then may a conversion freeze the book.
        if (!book.VoiceFix.Settled)
            problems.Add("The voice fix-up is unsettled; run it or skip it before starting a conversion.");
        CastReadiness readiness = book.Cast.Readiness;
        if (!readiness.Complete)
        {
            problems.Add(
                "The cast is not ready to convert: "
                + string.Join(" ", readiness.Problems.Select(problem => problem.Reason)));
        }
        if (_providers.Providers.Count == 0)
            problems.Add("No speech provider is wired into the workflow for synthesis.");
        return new ConversionStart(problems.Count == 0, problems);
    }

    /// <summary>
    /// The checkpoint's voice-fix record: Skip freezes the explicit uncorrected answer with no
    /// entry and no counts, while a settled idle or corrected stage freezes what the pass applied.
    /// The start gate refuses every unsettled stage, so a running or failed one never reaches here.
    /// </summary>
    private static SnapshotVoiceFix SnapshotRecord(VoiceFixStage stage) => stage.Phase switch
    {
        VoiceFixPassPhase.Skipped => new SnapshotVoiceFix("skipped", "", 0, 0),
        VoiceFixPassPhase.Corrected or VoiceFixPassPhase.NotRun => new SnapshotVoiceFix(
            "applied",
            stage.Progress.EntryName ?? "",
            stage.Progress.BlockCount,
            stage.Progress.Corrections),
        _ => throw new InvalidOperationException(
            $"A conversion cannot freeze the voice fix-up while it is {stage.Phase}."),
    };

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
        ConversionStart start = StartGate(importing: false);
        if (!start.Allowed)
            throw new InvalidOperationException(start.Message);

        // The gate admitted this book; this read is the attempt's own starting state: the import
        // it plans from, the analysis its roles come from, and the cast it freezes, so the
        // checkpoint can never pair a role list with an assignment or readiness answer from
        // another state of the book.
        BookSnapshot book = ReadSnapshot();
        if (book.Import is not { } import || book.Analysis is not { } analysis)
            throw new InvalidOperationException("The book changed while the conversion was starting.");
        CastSnapshot cast = book.Cast;
        CastReadiness readiness = cast.Readiness;

        BookState.RunScope scope = _state.BeginConversionRun();
        try
        {
            // A token cancelled before the checkpoint leaves no durable state at all, so the
            // conversion never starts and its stage stays null: cancellation is not a failure.
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(new ConversionProgress("chunking", 0, 0));
            SetConversionStage(
                ConversionStage.Chunking, SynthesisGroupWidths.None, completed: 0, total: 0);

            // The identity is captured before the chunk stream because it names the providers that
            // will actually synthesize this book, and their narrowest chunk limit is the one every
            // chunk must fit: the stream is planned once, for all of them.
            SynthesisIdentity identity = _identitySource(ParticipatingProviders(cast));
            if (identity.Providers.Count == 0)
                throw new InvalidOperationException("Nothing to convert: the cast holds no voice to synthesize with.");
            IReadOnlyList<Chapter> included = import.IncludedChapters;
            IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
                included, analysis, identity.Providers.Min(section => section.ChunkLimitCharacters));
            cancellation.ThrowIfCancellationRequested();

            SynthesisGroupWidths widths = identity.GroupWidths;
            progress?.Report(new ConversionProgress("checkpoint", 0, chunks.Count));
            SetConversionStage(
                ConversionStage.Checkpoint, widths, completed: 0, total: chunks.Count);

            ConversionSnapshot snapshot = ConversionSnapshot.Create(
                import, analysis, chunks, readiness, cast.Roles,
                role => cast.StateOf(role)?.Assignment,
                role => cast.StateOf(role)?.Fallback,
                cast.Round,
                cast.Accents,
                identity,
                _requestedConcurrency, widths.Total, _requestedConcurrency > widths.Total, _outputPolicy,
                voiceFix: SnapshotRecord(book.VoiceFix));
            byte[] snapshotBytes = snapshot.Serialize();
            try
            {
                AtomicFile.WriteAllBytesAtomic(import.Tree.Snapshot, snapshotBytes, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The conversion checkpoint could not be written: {ex.Message}");
            }

            string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
            _state.Update(facts =>
            {
                facts.ConversionStarted = true;
                facts.ConversionStatus = facts.ConversionStatus with { CheckpointWritten = true };
            });
            try
            {
                ConversionRecoveryLedger.WriteInitial(
                    import.Tree.Recovery, import.ConversionId, snapshotSha256);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The unfinished-conversion record could not be written: {ex.Message}");
            }

            SetConversionStage(ConversionStage.Synthesis, widths, completed: 0, total: chunks.Count);
            progress?.Report(new ConversionProgress("synthesizing", 0, chunks.Count));

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: snapshot,
                Tree: import.Tree,
                SnapshotSha256: snapshotSha256,
                FrozenIdentity: identity,
                Chunks: chunks,
                SeededChunks: [],
                SeededEntries: [],
                SeededParts: [],
                Synthesize: true,
                Widths: widths,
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
            SetConversionPhase(ConversionPhase.Cancelled, _state.ReadStatus().Stage, failure: null);
            throw;
        }
        catch (Exception unexpected)
        {
            SetUnexpectedConversionFailure(ConversionFailureKind.StartStopped, unexpected);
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
    /// only the missing chunks are synthesized. The run's request widths are recomputed from the
    /// current provider descriptions — the group summary is scheduling data — while the audio
    /// identity and the frozen output policy stay the snapshot's. Already-recorded parts are
    /// re-validated and reused; missing or incomplete
    /// parts are exported again, both metadata copies are written (or confirmed), and the work
    /// tree is then removed. A catalog failure, an unusable assigned voice, or a changed audio
    /// identity stops visibly before any request and keeps the committed chunks. Cancellation
    /// keeps committed work and never commits a late result; a cancellation before cleanup starts
    /// leaves the offer in place.
    /// </summary>
    public async Task ResumeConversionAsync(
        CancellationToken cancellation, IProgress<ConversionProgress>? progress = null)
    {
        BookSnapshot book = ReadSnapshot();
        if (book.ConversionInFlight)
        {
            throw new InvalidOperationException(
                "A conversion run is already active; one conversion may run at a time.");
        }
        UnfinishedConversion offered = book.Unfinished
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
        if (_providers.Providers.Count == 0)
            throw new InvalidOperationException("No speech provider is wired into the workflow for synthesis.");

        BookState.RunScope scope = _state.BeginConversionRun();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ConversionRecoveryRecord record = ConversionRecovery.TryLoad(offered.Tree)
                ?? throw new InvalidOperationException(
                    "The unfinished conversion is no longer readable; it may have been discarded.");
            // Mark the book frozen before any fallible work, because the snapshot is the truth from
            // here on even when validation or the catalog stops the resume.
            RestoreFromSnapshot(record);

            SynthesisIdentity frozen = SnapshotIdentity(record.Snapshot);
            RecoveryValidation validation = ConversionRecovery.ValidateAndRepair(record, frozen);
            IReadOnlyList<RecoveryPart> recordedParts = record.Recovery.Parts ?? [];
            ConversionRecovery.WriteRecovery(record, validation.Entries, recordedParts);
            SynthesisChunk[] chunks = [.. record.Snapshot.Chunks];
            var validIndices = validation.Entries.Select(entry => entry.ChunkIndex).ToHashSet();
            SynthesisChunk[] remaining = chunks
                .Where(chunk => !validIndices.Contains(chunk.Index))
                .ToArray();
            UpdateConversion(status => status with
            {
                CompletedChunks = validation.Entries.Count,
                TotalChunks = chunks.Length,
            });

            bool needsSynthesis = remaining.Length > 0;
            SynthesisGroupWidths widths;
            if (needsSynthesis)
            {
                // The catalog is a blocking worker round-trip; keep it off the caller's thread so
                // the launch screen stays responsive while the offer is being resumed. What comes
                // back only updates the catalog and its revisions: a refresh that fails leaves the
                // previous catalog in place, and the voice check below is the only gate, because a
                // stale catalog still names the voices that exist.
                await Task.Run(() => RefreshCatalogCore(cancellation), cancellation).ConfigureAwait(false);

                SynthesisIdentity current = _identitySource(
                    [.. frozen.Providers.Select(section => section.ProviderId)]);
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
                widths = current.GroupWidths;
                SetConversionStage(
                    ConversionStage.Synthesis,
                    widths,
                    validation.Entries.Count,
                    chunks.Length);
                progress?.Report(new ConversionProgress("synthesizing", validation.Entries.Count, chunks.Length));
            }
            else
            {
                // Every chunk is already committed: nothing will be synthesized, so resume needs
                // no network round-trip. The restored cast reads as unverified until a refresh,
                // and the missing-voice reason is established when speech is actually resumed.
                widths = frozen.GroupWidths;
                // No synthesis runs, so no stage report carries these; the settled status must
                // still name the widths this resume would have used.
                UpdateConversion(status => status with { Widths = widths });
            }

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: record.Snapshot,
                Tree: record.Tree,
                SnapshotSha256: record.SnapshotSha256,
                FrozenIdentity: frozen,
                Chunks: chunks,
                SeededChunks: validation.Committed,
                SeededEntries: validation.Entries,
                SeededParts: recordedParts,
                Synthesize: needsSynthesis,
                Widths: widths,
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
            SetConversionPhase(ConversionPhase.Cancelled, _state.ReadStatus().Stage, failure: null);
            throw;
        }
        catch (Exception unexpected)
        {
            SetUnexpectedConversionFailure(ConversionFailureKind.ResumeStopped, unexpected);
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
        BookState.RunScope scope = _state.BeginConversionRun();
        try
        {
            _state.Update(facts =>
            {
                facts.ConversionStarted = true;
                facts.ConversionStatus = facts.ConversionStatus with { CheckpointWritten = true };
            });
            // Finalization committed every planned part, so the recorded parts are both the
            // completed and the total count the settled line reports. A marker-only survivor kept
            // that record even though its snapshot is gone.
            int finalParts = work.Pair?.Recovery.Parts?.Count ?? 0;
            if (work.Pair is null && ConversionRecovery.TryLoadCleanupMarker(work.Tree) is { } marker)
                finalParts = marker.Recovery.Parts?.Count ?? 0;
            UpdateConversion(status => status with
            {
                CompletedChunks = work.CommittedChunks,
                TotalChunks = work.TotalChunks,
                CompletedParts = finalParts,
                TotalParts = finalParts,
            });
            SetConversionPhase(ConversionPhase.Cleaning, ConversionStage.Cleanup, failure: null);
            progress?.Report(new ConversionProgress("cleaning", work.TotalChunks, work.TotalChunks));
            // The delete itself is never cancelled: a half-deleted tree only leaves residue the
            // next attempt has to remove anyway, and the committed outputs are already final.
            await Task.Run(() => ConversionCleanup.Run(work.Tree, _workspace.WorkParent), CancellationToken.None)
                .ConfigureAwait(false);
            CompleteBook();
            ConversionStatus settled = _state.ReadStatus();
            progress?.Report(new ConversionProgress(
                "completed",
                settled.CompletedChunks,
                settled.TotalChunks,
                settled.CompletedParts,
                settled.TotalParts));
        }
        catch (ConversionCleanupException ex)
        {
            ConversionCleanup.RecordFailure(work.Tree, ex.Message);
            var failure = new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            SetConversionFailure(failure);
            throw failure;
        }
        catch (OperationCanceledException)
        {
            // Nothing was deleted: keep the phase exactly as it was and leave the offer in place.
            throw;
        }
        catch (Exception unexpected)
        {
            SetUnexpectedConversionFailure(ConversionFailureKind.ResumeStopped, unexpected);
            throw;
        }
        finally
        {
            RefreshRecoveryOffers();
            scope.Dispose();
        }
    }
}
