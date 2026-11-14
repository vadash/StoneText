using System.Security.Cryptography;
using System.Threading.Channels;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Driving a frozen conversion run to its end, settling its stage, and recording its failure.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Runs one frozen conversion through its full lifecycle: optional bounded synthesis, the
    /// overlapping chapter export, the metadata finalization, and finally the removal of the
    /// conversion's owned work tree. Every chunk, part, and cleaning step is reported; export
    /// failures win over the cancellation they cause in synthesis, a cancelled run keeps its
    /// committed work without finalizing, and a started cleanup always runs to its end.
    /// </summary>
    private async Task RunFrozenConversionAsync(FrozenConversionRequest request)
    {
        (
            ConversionSnapshot snapshot,
            ConversionWorkTree tree,
            string snapshotSha256,
            SynthesisIdentity frozenIdentity,
            IReadOnlyList<SynthesisChunk> chunks,
            IReadOnlyList<CommittedChunk> seededChunks,
            IReadOnlyList<RecoveryChunk> seededEntries,
            IReadOnlyList<RecoveryPart> seededParts,
            bool synthesize,
            SynthesisGroupWidths widths,
            CancellationTokenSource runCancellation,
            IProgress<ConversionProgress>? progress,
            string? recoveryPhase,
            RecoveryFinalization? finalization) = request;
        // The plan measures the real spawn command line, so it needs the DATA root the export's
        // work tree and book folder live under; tree.Root is DataRoot/work/<conversion id>.
        PartPlan plan = ChapterPartPlanner.Plan(snapshot, DataRoot);
        // The reservations the checkpoint froze: the voices a role switches to once its online
        // voice failed twice, so a resume never re-derives them from the cast.
        Dictionary<string, VoiceReference> reserved = snapshot.Assignments
            .Where(assignment => assignment.Fallback is not null)
            .ToDictionary(
                assignment => assignment.Role,
                assignment => assignment.Fallback!,
                StringComparer.Ordinal);
        var tally = new FallbackTally(reserved);
        // Seeded chunks were committed by an earlier attempt of this book, so a resumed run that
        // synthesizes nothing still reports the fallback chunks it inherited.
        foreach (CommittedChunk seeded in seededChunks)
            tally.Note(seeded);
        _state.Update(facts =>
        {
            facts.ConversionStatus = facts.ConversionStatus with
            {
                TotalParts = plan.TotalParts,
                CompletedParts = 0,
                FallbackChunks = tally.Chunks,
                FallbackRoles = tally.Roles,
            };
            facts.ConversionSynthesisSettled = !synthesize;
        });
        var recovery = new ConversionRecoveryLedger(
            tree.Recovery,
            snapshot.ConversionId,
            snapshotSha256,
            seededEntries,
            seededParts,
            recoveryPhase,
            finalization);

        IOpusPartEncoder encoder;
        try
        {
            encoder = _exportEncoderFactory();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ConversionFailedException(ConversionStage.Export, ex.Message);
        }

        using (encoder)
        {
            var export = new ConversionExportRun(
                snapshot,
                plan,
                tree,
                _workspace.BooksParent,
                encoder,
                _exportConcurrency,
                recovery,
                runCancellation,
                (completed, part) => OnPartsCommitted(completed, part, chunks.Count, progress));

            ChannelWriter<CommittedChunk>? commits = null;
            IAsyncEnumerable<CommittedChunk> delivered = AsyncEnumerable.Empty<CommittedChunk>();
            ConversionRun? run = null;
            if (synthesize)
            {
                // Synthesis commits ahead of export readiness, so the stream is unbounded to keep
                // the batches off a slow export, and the export pump is its only reader.
                Channel<CommittedChunk> channel = Channel.CreateUnbounded<CommittedChunk>(
                    new UnboundedChannelOptions { SingleReader = true });
                commits = channel.Writer;
                delivered = channel.Reader.ReadAllAsync();
                Dictionary<string, VoiceReference> voices = snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => new VoiceReference(assignment.Provider, assignment.VoiceId),
                    StringComparer.Ordinal);
                // The same reservations the tally counts against, so a chunk can only be counted as
                // fallback for the role whose reservation actually voiced it.
                var fallbacks = new FallbackPlan(reserved);
                run = new ConversionRun(
                    _providers,
                    chunks,
                    voices,
                    fallbacks,
                    tree,
                    recovery,
                    frozenIdentity,
                    _identitySource,
                    runCancellation,
                    committed => OnChunkCommitted(
                        committed, tally, channel.Writer, widths, chunks.Count, progress),
                    sampleDecoder: CreateSampleDecoder(),
                    popKept: OnChunkPopKept);
            }

            if (run is null)
            {
                SetConversionPhase(
                    ConversionPhase.Exporting, ConversionStage.Export, failure: null);
                progress?.Report(new ConversionProgress(
                    "exporting", chunks.Count, chunks.Count, 0, plan.TotalParts));
            }

            Task? synthesis = run?.RunAsync();
            recovery.BeginExport();
            Task exportTask = export.RunAsync(new CommittedChunkFeed(seededChunks, delivered));

            Exception? synthesisError = null;
            if (synthesis is not null)
            {
                try
                {
                    await synthesis.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    synthesisError = ex;
                }
                try
                {
                    _state.Update(facts =>
                    {
                        facts.ConversionSynthesisSettled = true;
                    });
                    if (synthesisError is null)
                    {
                        SetConversionPhase(
                            ConversionPhase.Exporting, ConversionStage.Export, failure: null);
                        progress?.Report(new ConversionProgress(
                            "exporting", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
                    }
                }
                finally
                {
                    commits?.TryComplete();
                }
            }

            Exception? exportError = null;
            try
            {
                await exportTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                exportError = ex;
            }

            if (export.Failure is { } exportFailure)
                throw exportFailure;
            if (exportError is not null)
            {
                throw new ConversionFailedException(
                    ConversionStage.Export, $"The export stopped unexpectedly: {exportError.Message}");
            }
            if (synthesisError is not null)
                throw synthesisError;

            // A cancelled run keeps its committed work and never finalizes a book the user stopped.
            runCancellation.Token.ThrowIfCancellationRequested();
            UpdateConversion(status => status with { CompletedChunks = chunks.Count, CompletedParts = export.CompletedParts });
            SetConversionPhase(
                ConversionPhase.Finalizing, ConversionStage.Finalize, failure: null);
            progress?.Report(new ConversionProgress(
                "finalizing", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            ConversionFinalization.Run(snapshot, plan, _workspace.BooksParent, recovery);
            SetConversionPhase(
                ConversionPhase.Finalized, ConversionStage.Finalize, failure: null);
            progress?.Report(new ConversionProgress(
                "finalized", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));

            // Cleanup is not cancellable: the run's token was honoured before finalization, and a
            // delete that stopped midway would only leave residue. Started deletion runs to its
            // end, so the book either completes or names exactly why it could not.
            SetConversionPhase(
                ConversionPhase.Cleaning, ConversionStage.Cleanup, failure: null);
            progress?.Report(new ConversionProgress(
                "cleaning", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            try
            {
                ConversionCleanup.Run(tree, _workspace.WorkParent);
            }
            catch (ConversionCleanupException ex)
            {
                ConversionCleanup.RecordFailure(tree, ex.Message);
                throw new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            }

            CompleteBook();
            progress?.Report(new ConversionProgress(
                "completed", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
        }
    }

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

    private void OnChunkCommitted(
        CommittedChunk committed,
        FallbackTally tally,
        ChannelWriter<CommittedChunk> commits,
        SynthesisGroupWidths widths,
        int totalChunks,
        IProgress<ConversionProgress>? progress)
    {
        ConversionStatus status = _state.Update(facts =>
        {
            // The note and the status it lands in are one step under the gate, so a reader never
            // sees a fallback count from a different commit than the chunk counter beside it.
            tally.Note(committed);
            ConversionStatus next = facts.ConversionStatus with
            {
                Phase = ConversionPhase.Synthesizing,
                Stage = ConversionStage.Synthesis,
                Widths = widths,
                CompletedChunks = facts.ConversionStatus.CompletedChunks + 1,
                TotalChunks = totalChunks,
                Failure = null,
                FallbackChunks = tally.Chunks,
                FallbackRoles = tally.Roles,
            };
            facts.ConversionStatus = next;
            return next;
        });
        commits.TryWrite(committed);
        progress?.Report(new ConversionProgress(
            "synthesizing", status.CompletedChunks, totalChunks, status.CompletedParts, status.TotalParts));
    }

    /// <summary>
    /// The decoder the commit gate's pop check scans with, or null when the composition bound none
    /// or the bundled tools are missing. A missing pair warns and leaves the check unbound: the
    /// export already names that failure, and a synthesis run must not stop over a diagnostic.
    /// </summary>
    private ISampleDecoder? CreateSampleDecoder()
    {
        try
        {
            return _createSampleDecoder?.Invoke();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "The native pop check is unavailable for this conversion.");
            return null;
        }
    }

    /// <summary>
    /// Records one chunk whose first attempt was kept because a native pop came back after the one
    /// regeneration. The warning names the chunk in the log and on the stage line, and it never
    /// stops the run: the audio is committed and the export proceeds.
    /// </summary>
    private void OnChunkPopKept(string chunkId)
    {
        Log.Warning(
            "Chunk {ChunkId} kept its first attempt: a native pop came back after its one regeneration.",
            chunkId);
        _state.Update(facts =>
        {
            ConversionStatus status = facts.ConversionStatus;
            facts.ConversionStatus = status with
            {
                PopKeptChunks = [.. status.PopKeptChunks, chunkId],
            };
        });
    }

    private void OnPartsCommitted(
        int completed,
        PlannedPart? part,
        int totalChunks,
        IProgress<ConversionProgress>? progress)
    {
        var (synthesisSettled, status) = _state.Update(facts =>
        {
            bool settled = facts.ConversionSynthesisSettled;
            ConversionStatus next = facts.ConversionStatus with
            {
                CompletedParts = completed,
                Phase = settled && completed < facts.ConversionStatus.TotalParts
                    ? ConversionPhase.Exporting
                    : facts.ConversionStatus.Phase,
                Stage = settled && completed < facts.ConversionStatus.TotalParts
                    ? ConversionStage.Export
                    : facts.ConversionStatus.Stage,
            };
            // The FileName check keeps a repeated report harmless. A resumed run's seeded parts
            // arrive with a null part, so an earlier attempt's work is never claimed here.
            if (part is not null
                && !next.CompletedPartFacts.Any(fact =>
                    string.Equals(fact.FileName, part.FileName, StringComparison.Ordinal)))
            {
                next = next with
                {
                    CompletedPartFacts = [.. next.CompletedPartFacts, ToPartFact(part)],
                };
            }
            facts.ConversionStatus = next;
            return (settled, next);
        });
        progress?.Report(new ConversionProgress(
            synthesisSettled ? "exporting" : "synthesizing", status.CompletedChunks, totalChunks, completed, status.TotalParts));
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

    /// <summary>
    /// Counts the chunks a role's reserved fallback voice voiced, per role, for the run's status.
    /// A chunk counts by the voice its commit recorded, so a seeded chunk of a resumed run counts
    /// exactly like a fresh one, and a chunk voiced by the role's assigned voice never counts.
    /// </summary>
    private sealed class FallbackTally(IReadOnlyDictionary<string, VoiceReference> reserved)
    {
        private readonly Dictionary<string, int> _chunks = new(StringComparer.Ordinal);

        public int Chunks => _chunks.Values.Sum();

        /// <summary>The role keys with at least one fallback chunk, sorted ordinal for a stable line.</summary>
        public IReadOnlyList<string> Roles => [.. _chunks.Keys.OrderBy(role => role, StringComparer.Ordinal)];

        public void Note(CommittedChunk committed)
        {
            if (committed.Voice is not { } voice
                || !reserved.TryGetValue(committed.Chunk.Role, out VoiceReference? fallback)
                || fallback != voice)
                return;
            _chunks[committed.Chunk.Role] = _chunks.GetValueOrDefault(committed.Chunk.Role) + 1;
        }
    }
}
