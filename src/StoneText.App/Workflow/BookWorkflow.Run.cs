using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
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
            string workRoot,
            string snapshotSha256,
            SynthesisIdentity frozenIdentity,
            IReadOnlyList<SynthesisChunk> chunks,
            IReadOnlyList<CommittedChunk> seededChunks,
            IReadOnlyList<RecoveryChunk> seededEntries,
            IReadOnlyList<RecoveryPart> seededParts,
            IEdgeSpeechProvider? synthesisProvider,
            int effectiveConcurrency,
            bool concurrencyCapped,
            CancellationTokenSource runCancellation,
            IProgress<ConversionProgress>? progress,
            string? recoveryPhase,
            RecoveryFinalization? finalization) = request;
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        _conversionTotalParts = plan.TotalParts;
        _conversionCompletedParts = 0;
        _conversionSynthesisSettled = synthesisProvider is null;
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkspace.RecoveryPath(workRoot),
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
                workRoot,
                _workspace.BooksParent,
                encoder,
                _exportConcurrency,
                recovery,
                runCancellation,
                completed => OnPartsCommitted(completed, chunks.Count, progress));
            export.SeedCommitted(seededChunks);

            ConversionRun? run = null;
            if (synthesisProvider is not null)
            {
                Dictionary<string, VoiceReference> voices = snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => new VoiceReference(assignment.Provider, assignment.VoiceId),
                    StringComparer.Ordinal);
                run = new ConversionRun(
                    synthesisProvider,
                    chunks,
                    voices,
                    workRoot,
                    recovery,
                    frozenIdentity,
                    _identitySource,
                    effectiveConcurrency,
                    runCancellation,
                    committed => OnChunkCommitted(
                        committed, export, effectiveConcurrency, concurrencyCapped, chunks.Count, progress));
            }

            if (run is null)
            {
                SetConversionPhase(
                    ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
                progress?.Report(new ConversionProgress(
                    "exporting", chunks.Count, chunks.Count, 0, plan.TotalParts));
            }

            Task? synthesis = run?.RunAsync();
            recovery.BeginExport();
            Task exportTask = export.RunAsync();
            if (synthesis is null)
                export.SettleSynthesis();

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
                _conversionSynthesisSettled = true;
                export.SettleSynthesis();
                if (synthesisError is null)
                {
                    SetConversionPhase(
                        ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
                    progress?.Report(new ConversionProgress(
                        "exporting", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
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

            _conversionCompletedChunks = chunks.Count;
            _conversionCompletedParts = export.CompletedParts;
            // A cancelled run keeps its committed work and never finalizes a book the user stopped.
            runCancellation.Token.ThrowIfCancellationRequested();
            SetConversionPhase(
                ConversionPhase.Finalizing, ConversionStage.Finalize, StageLabel(ConversionStage.Finalize), failure: null);
            progress?.Report(new ConversionProgress(
                "finalizing", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            ConversionFinalization.Run(snapshot, plan, _workspace.BooksParent, recovery);
            SetConversionPhase(
                ConversionPhase.Finalized, ConversionStage.Finalize, "finalized", failure: null);
            progress?.Report(new ConversionProgress(
                "finalized", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));

            // Cleanup is not cancellable: the run's token was honoured before finalization, and a
            // delete that stopped midway would only leave residue. Started deletion runs to its
            // end, so the book either completes or names exactly why it could not.
            SetConversionPhase(
                ConversionPhase.Cleaning, ConversionStage.Cleanup, "cleaning", failure: null);
            progress?.Report(new ConversionProgress(
                "cleaning", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            try
            {
                ConversionCleanup.Run(workRoot, _workspace.WorkParent);
            }
            catch (ConversionCleanupException ex)
            {
                ConversionCleanup.RecordFailure(workRoot, ex.Message);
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
        int completedChunks = _conversionCompletedChunks;
        int totalChunks = _conversionTotalChunks;
        int completedParts = _conversionCompletedParts;
        int totalParts = _conversionTotalParts;
        int effectiveConcurrency = _conversionEffectiveConcurrency;
        bool concurrencyCapped = _conversionConcurrencyCapped;
        ResetBookState();
        _conversionStatus = new ConversionStatus(
            ConversionPhase.Completed,
            Stage: null,
            "completed",
            completedChunks,
            totalChunks,
            completedParts,
            totalParts,
            _requestedConcurrency,
            effectiveConcurrency,
            concurrencyCapped,
            Failure: null,
            SnapshotPath: null);
    }

    private void OnChunkCommitted(
        CommittedChunk committed,
        ConversionExportRun export,
        int effectiveConcurrency,
        bool concurrencyCapped,
        int totalChunks,
        IProgress<ConversionProgress>? progress)
    {
        int completed = Interlocked.Increment(ref _conversionCompletedChunks);
        SetConversionStage(ConversionStage.Synthesis, effectiveConcurrency, concurrencyCapped, completed, totalChunks);
        export.ChunkCommitted(committed);
        progress?.Report(new ConversionProgress(
            "synthesizing",
            completed,
            totalChunks,
            Volatile.Read(ref _conversionCompletedParts),
            Volatile.Read(ref _conversionTotalParts)));
    }

    private void OnPartsCommitted(int completed, int totalChunks, IProgress<ConversionProgress>? progress)
    {
        Volatile.Write(ref _conversionCompletedParts, completed);
        bool synthesisSettled = Volatile.Read(ref _conversionSynthesisSettled);
        if (synthesisSettled && completed < _conversionTotalParts)
        {
            SetConversionPhase(
                ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
        }
        progress?.Report(new ConversionProgress(
            synthesisSettled ? "exporting" : "synthesizing",
            Volatile.Read(ref _conversionCompletedChunks),
            totalChunks,
            completed,
            _conversionTotalParts));
    }

    /// <summary>
    /// Sets the settled failure phase. A cleanup failure is not a lost conversion — every output
    /// and both metadata copies are committed — so it reads as cleanup pending and the offer stays
    /// in place; every other stage reads as a failed attempt.
    /// </summary>
    private void SetConversionFailure(ConversionFailedException failure)
    {
        if (failure.Stage == ConversionStage.Cleanup)
        {
            SetConversionPhase(
                ConversionPhase.CleanupPending, failure.Stage, "cleanup pending", ToFailure(failure));
            return;
        }
        SetConversionPhase(ConversionPhase.Failed, failure.Stage, "failed", ToFailure(failure));
    }

    private static ConversionFailure ToFailure(ConversionFailedException failure) =>
        new(
            failure.Stage,
            StageLabel(failure.Stage),
            failure.ChunkIndex,
            failure.ChunkId,
            failure.Role,
            failure.Reason,
            failure.ChapterSpineIndex,
            failure.PartFileName);

    private static string StageLabel(ConversionStage stage) => stage switch
    {
        ConversionStage.Chunking => "chunking text",
        ConversionStage.Checkpoint => "writing the conversion checkpoint",
        ConversionStage.Export => "exporting chapter parts",
        ConversionStage.Finalize => "finalizing the book",
        ConversionStage.Cleanup => "cleanup",
        _ => "synthesizing speech",
    };

    private void SetConversionStage(
        ConversionStage stage, int effectiveConcurrency, bool concurrencyCapped, int completed, int total)
    {
        _conversionEffectiveConcurrency = effectiveConcurrency;
        _conversionConcurrencyCapped = concurrencyCapped;
        _conversionCompletedChunks = completed;
        _conversionTotalChunks = total;
        SetConversionPhase(ConversionPhase.Synthesizing, stage, StageLabel(stage), failure: null);
    }

    private void SetConversionPhase(
        ConversionPhase phase, ConversionStage? stage, string stageLabel, ConversionFailure? failure) =>
        _conversionStatus = new ConversionStatus(
            phase,
            stage,
            stageLabel,
            _conversionCompletedChunks,
            _conversionTotalChunks,
            _conversionCompletedParts,
            _conversionTotalParts,
            _requestedConcurrency,
            _conversionEffectiveConcurrency,
            _conversionConcurrencyCapped,
            failure,
            _snapshotPath);
}
