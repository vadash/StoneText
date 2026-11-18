using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Driving a frozen conversion run to its end, settling its stage, and recording its failure.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// The facts one attempt's preparation froze: the checkpoint and identity it validates
    /// against, the retained work tree, the chunk stream, the already-committed state a resume
    /// starts from, and the point the recovery record reached. The driver adds every
    /// collaborator and the linked cancellation.
    /// </summary>
    private sealed record FrozenFacts(
        ConversionSnapshot Snapshot,
        ConversionWorkTree Tree,
        string SnapshotSha256,
        SynthesisIdentity Identity,
        IReadOnlyList<SynthesisChunk> Chunks,
        SeededConversion Seeded,
        RecoveryContinuation Continuation);

    /// <summary>
    /// One admitted conversion attempt. A run carries the frozen facts its preparation built;
    /// cleanup-only carries the finalized tree and the counts its settled line reports.
    /// </summary>
    private abstract record ConversionAttempt
    {
        /// <summary>
        /// A full frozen run over the facts its preparation froze. The driver wires the request
        /// and owns its linked cancellation.
        /// </summary>
        internal sealed record Run(FrozenFacts Facts) : ConversionAttempt;

        /// <summary>
        /// Removing the working data of an already-finalized conversion: the tree and the
        /// completed chunk and part counts.
        /// </summary>
        internal sealed record Cleanup(
            ConversionWorkTree Tree, int CommittedChunks, int TotalChunks, int FinalParts)
            : ConversionAttempt;
    }

    /// <summary>
    /// Runs one admitted attempt under the single-flight scope and settles its outcome. The driver
    /// owns the scope, wires the run's one request from the prepared facts, the typed and
    /// unexpected failure mapping, and the recovery refresh; the entry owns its guards and
    /// prepares the attempt inside this scope. A cancellation settles the phase as the entry says:
    /// a run records Cancelled, while cleanup-only keeps the phase because nothing was deleted.
    /// </summary>
    private async Task ExecuteAttemptAsync(
        ConversionFailureKind unexpectedKind,
        Func<Task<ConversionAttempt>> prepare,
        bool cancellationKeepsPhase,
        IProgress<ConversionProgress>? progress,
        CancellationToken cancellation)
    {
        BookState.RunScope scope = _state.BeginConversionRun();
        try
        {
            ConversionAttempt attempt = await prepare().ConfigureAwait(false);
            switch (attempt)
            {
                case ConversionAttempt.Run run:
                    // Disposal happens as the run leaves this block, before the catch below maps
                    // its failure.
                    using (CancellationTokenSource runCancellation =
                        CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token))
                    {
                        FrozenConversionRequest request =
                            WireRequest(run.Facts, runCancellation, progress);
                        await RunFrozenConversionAsync(request, progress).ConfigureAwait(false);
                    }
                    break;
                case ConversionAttempt.Cleanup cleanup:
                    try
                    {
                        await RunCleanupAttemptAsync(cleanup, progress).ConfigureAwait(false);
                    }
                    catch (ConversionCleanupException ex)
                    {
                        ConversionCleanup.RecordFailure(cleanup.Tree, ex.Message);
                        throw new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
                    }
                    break;
                default:
                    throw new InvalidOperationException("Unknown conversion attempt.");
            }
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            // Cleanup deleted nothing, so its phase stays exactly as it was.
            if (!cancellationKeepsPhase)
                SetConversionPhase(ConversionPhase.Cancelled, _state.ReadStatus().Stage, failure: null);
            throw;
        }
        catch (Exception unexpected)
        {
            SetUnexpectedConversionFailure(unexpectedKind, unexpected);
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
    /// Removes the owned working data of an already-finalized conversion and completes the book.
    /// The committed audio and both metadata copies are never read or rewritten.
    /// </summary>
    private async Task RunCleanupAttemptAsync(
        ConversionAttempt.Cleanup cleanup, IProgress<ConversionProgress>? progress)
    {
        _state.Update(facts =>
        {
            facts.ConversionStarted = true;
            facts.ConversionStatus = facts.ConversionStatus with { CheckpointWritten = true };
        });
        UpdateConversion(status => status with
        {
            CompletedChunks = cleanup.CommittedChunks,
            TotalChunks = cleanup.TotalChunks,
            CompletedParts = cleanup.FinalParts,
            TotalParts = cleanup.FinalParts,
        });
        SetConversionPhase(ConversionPhase.Cleaning, ConversionStage.Cleanup, failure: null);
        progress?.Report(new ConversionProgress("cleaning", cleanup.TotalChunks, cleanup.TotalChunks));
        // The delete itself is never cancelled: a half-deleted tree only leaves residue the next
        // attempt has to remove anyway, and the committed outputs are already final.
        await Task.Run(() => ConversionCleanup.Run(cleanup.Tree, _workspace.WorkParent), CancellationToken.None)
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

    /// <summary>
    /// Wires the one frozen request a run executes. The preparation supplies the frozen facts and
    /// the driver supplies every collaborator the workflow owns, including the linked cancellation
    /// the run's synthesis and export share.
    /// </summary>
    private FrozenConversionRequest WireRequest(
        FrozenFacts facts,
        CancellationTokenSource runCancellation,
        IProgress<ConversionProgress>? progress) =>
        new(
            Snapshot: facts.Snapshot,
            Tree: facts.Tree,
            SnapshotSha256: facts.SnapshotSha256,
            FrozenIdentity: facts.Identity,
            Chunks: facts.Chunks,
            Seeded: facts.Seeded,
            RunCancellation: runCancellation,
            Report: update => OnConversionUpdate(update, progress),
            Providers: _providers,
            IdentitySource: _identitySource,
            CreateEncoder: _exportEncoderFactory,
            CreateSampleDecoder: _createSampleDecoder,
            DataRoot: DataRoot,
            BooksParent: _workspace.BooksParent,
            WorkParent: _workspace.WorkParent,
            ExportConcurrency: _exportConcurrency,
            Continuation: facts.Continuation);

    /// <summary>
    /// Runs one frozen conversion and writes every report of it into the live status. The runner
    /// owns the plan, the recovery record, the synthesis, the export, the finalization, and the
    /// cleanup; this workflow maps each report to the status and the screen's progress, and only
    /// completes the book once the runner has removed the conversion's work tree, so a failure
    /// leaves the offer in place.
    /// </summary>
    private async Task RunFrozenConversionAsync(
        FrozenConversionRequest request, IProgress<ConversionProgress>? progress)
    {
        FrozenConversionOutcome outcome = await new FrozenConversionRunner(request)
            .RunAsync()
            .ConfigureAwait(false);
        CompleteBook();
        progress?.Report(new ConversionProgress(
            "completed", outcome.CompletedChunks, outcome.TotalChunks, outcome.CompletedParts, outcome.TotalParts));
    }

    /// <summary>
    /// Writes one runner report into the live status and forwards its screen progress. Every
    /// member the report settles is copied under the book gate, so a reader never pairs a phase
    /// with a counter from another report; a report that advances no phase leaves the phase beside
    /// it alone. A phase report clears the standing failure line because the run advanced past it,
    /// a part is appended once and a reused part is never claimed, and a kept chunk is named once.
    /// </summary>
    private void OnConversionUpdate(FrozenConversionUpdate update, IProgress<ConversionProgress>? progress)
    {
        ConversionStatus status = _state.Update(facts =>
        {
            ConversionStatus next = facts.ConversionStatus;
            if (update.Phase is { } phase)
            {
                next = next with
                {
                    Phase = phase,
                    Stage = update.Stage,
                    Failure = null,
                    DiscardFailure = null,
                };
            }
            if (update.CompletedChunks is { } completedChunks)
                next = next with { CompletedChunks = completedChunks };
            if (update.TotalChunks is { } totalChunks)
                next = next with { TotalChunks = totalChunks };
            if (update.CompletedParts is { } completedParts)
                next = next with { CompletedParts = completedParts };
            if (update.TotalParts is { } totalParts)
                next = next with { TotalParts = totalParts };
            if (update.FallbackChunks is { } fallbackChunks)
                next = next with { FallbackChunks = fallbackChunks };
            if (update.FallbackRoles is { } fallbackRoles)
                next = next with { FallbackRoles = fallbackRoles };
            // The FileName check keeps a repeated report harmless. A resumed run's seeded parts
            // arrive with a null part, so an earlier attempt's work is never claimed here.
            if (update.CommittedPart is { } part
                && !next.CompletedPartFacts.Any(fact =>
                    string.Equals(fact.FileName, part.FileName, StringComparison.Ordinal)))
            {
                next = next with
                {
                    CompletedPartFacts = [.. next.CompletedPartFacts, ToPartFact(part)],
                };
            }
            if (update.PopKeptChunk is { } kept)
                next = next with { PopKeptChunks = [.. next.PopKeptChunks, kept] };
            if (update.SynthesisSettled is { } settled)
                facts.ConversionSynthesisSettled = settled;
            facts.ConversionStatus = next;
            return next;
        });
        if (update.PopKeptChunk is { } chunkId)
        {
            Log.Warning(
                "Chunk {ChunkId} kept its first attempt: a native pop came back after its one regeneration.",
                chunkId);
        }
        if (ProgressStageOf(update.Phase) is { } stage)
        {
            progress?.Report(new ConversionProgress(
                stage, status.CompletedChunks, status.TotalChunks, status.CompletedParts, status.TotalParts));
        }
    }

    /// <summary>
    /// The one progress word a phase reports, or null for a report the screen does not show as
    /// progress: the initial counts and a kept chunk settle facts without advancing the line.
    /// </summary>
    private static string? ProgressStageOf(ConversionPhase? phase) => phase switch
    {
        ConversionPhase.Synthesizing => "synthesizing",
        ConversionPhase.Exporting => "exporting",
        ConversionPhase.Finalizing => "finalizing",
        ConversionPhase.Finalized => "finalized",
        ConversionPhase.Cleaning => "cleaning",
        _ => null,
    };

    /// <summary>
    /// Settles a conversion whose work tree is gone: the book's import, analysis, cast, and
    /// recovery state are cleared so a fresh book can be imported, and the completed status keeps
    /// the counts and concurrency the run reported so the settled line stays truthful.
    /// </summary>
    private void CompleteBook()
    {
        _state.Update(facts =>
        {
            // The import is cleared below, so the completed status must carry the resolved folder
            // now: the receipt names where this attempt wrote, not where a later book would.
            string? outputFolder = facts.Import is { } import
                ? BookOutput.DirectoryFor(_workspace.BooksParent, import.BookStem, import.ConversionId)
                : null;
            ConversionStatus completed = facts.ConversionStatus with
            {
                Phase = ConversionPhase.Completed,
                Stage = null,
                Failure = null,
                DiscardFailure = null,
                OutputFolder = outputFolder,
            };
            ResetBookStateCore(facts);
            facts.ConversionStatus = completed;
        });
    }

    private static ConversionPartFact ToPartFact(PlannedPart part) => new(
        part.ChapterOrdinal,
        part.SpineIndex,
        part.PartIndex,
        part.PartCount,
        part.Chunks.Count,
        part.FileName);

    /// <summary>
    /// Sets the settled failure phase. A cleanup failure is not a lost conversion — every output
    /// and both metadata copies are committed — so it reads as cleanup pending and the offer stays
    /// in place; every other stage reads as a failed attempt.
    /// </summary>
    private void SetConversionFailure(ConversionFailedException failure)
    {
        Log.Error(failure, "Conversion failed at {Stage}.", failure.Stage);
        if (failure.Stage == ConversionStage.Cleanup)
        {
            SetConversionPhase(ConversionPhase.CleanupPending, failure.Stage, ToFailure(failure));
            return;
        }
        SetConversionPhase(ConversionPhase.Failed, failure.Stage, ToFailure(failure));
    }

    private static ConversionFailure ToFailure(ConversionFailedException failure) =>
        new(
            failure.Stage,
            failure.ChunkIndex,
            failure.ChunkId,
            failure.Role,
            failure.Reason,
            failure.ChapterSpineIndex,
            failure.PartFileName);

    private void SetConversionStage(
        ConversionStage stage, SynthesisGroupWidths widths, int completed, int total) =>
        UpdateConversion(status => status with
        {
            Phase = ConversionPhase.Synthesizing,
            Stage = stage,
            Widths = widths,
            CompletedChunks = completed,
            TotalChunks = total,
            Failure = null,
            DiscardFailure = null,
        });

    private void SetConversionPhase(
        ConversionPhase phase, ConversionStage? stage, ConversionFailure? failure) =>
        UpdateConversion(status => status with
        {
            Phase = phase,
            Stage = stage,
            Failure = failure,
            DiscardFailure = null,
        });

    /// <summary>
    /// Records an exception the workflow did not type, so the status owns its line and the
    /// settle sync shows the same text the screen receives. The caller rethrows into the settle
    /// path. The failure names the phase's stage, and synthesis when no stage was reached.
    /// </summary>
    private void SetUnexpectedConversionFailure(ConversionFailureKind kind, Exception unexpected)
    {
        ConversionStage stage = ConversionStage.Synthesis;
        UpdateConversion(status =>
        {
            stage = status.Stage ?? ConversionStage.Synthesis;
            return status with
            {
                Phase = ConversionPhase.Failed,
                DiscardFailure = null,
                Failure = new ConversionFailure(
                    stage,
                    ChunkIndex: null,
                    ChunkId: null,
                    Role: null,
                    Reason: unexpected.Message)
                {
                    Kind = kind,
                },
            };
        });
        Log.Error(unexpected, "Conversion failed at {Stage}.", stage);
    }

    /// <summary>
    /// Records a discard failure in its own slot, without changing the phase: the unfinished
    /// conversion is still offered and the failed phase's stage line is unchanged, so only the
    /// failure line reports the stop.
    /// </summary>
    private void RecordDiscardFailure(ConversionFailureKind kind, string reason)
    {
        _state.Update(facts =>
        {
            facts.ConversionStatus = facts.ConversionStatus with
            {
                DiscardFailure = new ConversionFailure(
                    ConversionStage.Cleanup,
                    ChunkIndex: null,
                    ChunkId: null,
                    Role: null,
                    Reason: reason)
                {
                    Kind = kind,
                },
            };
        });
    }

    /// <summary>
    /// The one write of the live conversion state: a whole-record replacement under the book gate,
    /// so a reader never pairs a phase with a counter from another report. The status is a record
    /// with every counter in it, so nothing outside it can publish a number the phase did not carry.
    /// </summary>
    private void UpdateConversion(Func<ConversionStatus, ConversionStatus> change)
    {
        _state.Update(facts =>
        {
            facts.ConversionStatus = change(facts.ConversionStatus);
        });
    }
}
