using System.Diagnostics;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Driving a frozen conversion run to its end, settling its stage, and recording its failure.</summary>
public sealed partial class BookWorkflow
{
    private int _popKeptChunks;

    private int _auditKeptChunks;

    private int _fallbackSwitches;

    /// <summary>What one admitted attempt does: a fresh checkpoint, a resume, or cleanup alone.</summary>
    private enum ConversionAttemptMode
    {
        Fresh,
        Resume,
        Cleanup,
    }

    /// <summary>
    /// One admitted conversion attempt. A run carries the frozen attempt its preparation built;
    /// cleanup-only carries the finalized tree and the counts its settled line reports.
    /// </summary>
    private abstract record ConversionAttempt
    {
        /// <summary>
        /// A full frozen run over the attempt its preparation froze. The driver composes the run
        /// context and owns its linked cancellation.
        /// </summary>
        internal sealed record Run(FrozenAttempt Attempt) : ConversionAttempt;

        /// <summary>
        /// Removing the working data of an already-finalized conversion: the tree, the book stem
        /// the output folder is named from, and the completed chunk and part counts.
        /// </summary>
        internal sealed record Cleanup(
            ConversionWorkTree Tree,
            string BookStem,
            int CommittedChunks,
            int TotalChunks,
            int FinalParts)
            : ConversionAttempt;
    }

    /// <summary>
    /// Runs one admitted attempt under the single-flight scope and settles its outcome. The driver
    /// owns the scope, composes the run context from the collaborators it owns, maps the typed and
    /// unexpected failures, and refreshes the recovery status; the entry owns its guards and
    /// prepares the attempt inside this scope. A cancellation settles the phase as the entry says:
    /// a run records Cancelled, while cleanup-only keeps the phase because nothing was deleted.
    /// </summary>
    private async Task ExecuteAttemptAsync(
        ConversionAttemptMode mode,
        ConversionFailureKind unexpectedKind,
        Func<Task<ConversionAttempt>> prepare,
        bool cancellationKeepsPhase,
        IProgress<ConversionProgress>? progress,
        CancellationToken cancellation)
    {
        BookState.RunScope scope = _state.BeginConversionRun();
        Volatile.Write(ref _popKeptChunks, 0);
        Volatile.Write(ref _auditKeptChunks, 0);
        Volatile.Write(ref _fallbackSwitches, 0);
        ConversionPhase phaseBeforePrepare = _state.ReadStatus().Phase;
        Stopwatch elapsed = Stopwatch.StartNew();
        ConversionAttempt? attempt = null;
        try
        {
            // Preparation can plan every chunk, write and fsync the checkpoint, or validate and
            // repair a recovered run; run it off the caller's thread so the UI stays responsive.
            attempt = await Task.Run(prepare).ConfigureAwait(false);
            ConversionStatus started = _state.ReadStatus();
            PartPlan? plan = attempt is ConversionAttempt.Run planned
                ? ChapterPartPlanner.Plan(planned.Attempt.Snapshot, DataRoot)
                : null;
            LogAttemptStart(mode, attempt, plan);
            // A preparation that froze the checkpoint already entered Synthesizing before any
            // runner report; the report only repeats that phase, so its first line is logged here.
            if (started.Phase != phaseBeforePrepare && TracesLifecyclePhase(started.Phase))
                LogPhaseEnter(started.Phase, started);
            switch (attempt)
            {
                case ConversionAttempt.Run run:
                    // Disposal happens as the run leaves this block, before the catch below maps
                    // its failure.
                    using (CancellationTokenSource runCancellation =
                        CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token))
                    {
                        string lexiconSha256 = run.Attempt.Identity.PronunciationLexiconSha256 ?? "";
                        var context = new FrozenRunContext(
                            Providers: _providers,
                            IdentitySource: participating => _identitySource(participating) with
                            {
                                PronunciationLexiconSha256 = lexiconSha256,
                            },
                            CreateEncoder: _exportEncoderFactory,
                            CreateSampleDecoder: _createSampleDecoder,
                            DataRoot: DataRoot,
                            BooksParent: _workspace.BooksParent,
                            WorkParent: _workspace.WorkParent,
                            ExportConcurrency: _exportConcurrency,
                            ValidationParallelism: _validationParallelism,
                            RunCancellation: runCancellation,
                            Report: update => OnConversionUpdate(update, progress),
                            RetryDelay: _retryDelay,
                            Clock: _clock,
                            CreateSynthesisTranscriber: _createSynthesisTranscriber,
                            CreateM4bPackager: _createM4bPackager);
                        await RunFrozenConversionAsync(
                            run.Attempt,
                            context,
                            plan ?? throw new InvalidOperationException("A frozen run was admitted without a part plan."),
                            progress).ConfigureAwait(false);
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
            LogAttemptComplete(attempt, elapsed);
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            if (attempt is not null)
                LogAttemptCancelled(attempt, _state.ReadStatus());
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
            int popKept = Volatile.Read(ref _popKeptChunks);
            if (popKept > 0)
            {
                Log.Warning(
                    "Conversion kept {PopKeptChunks} chunk(s) whose best playable attempt still carried a quality defect.",
                    popKept);
            }
            int auditKept = Volatile.Read(ref _auditKeptChunks);
            if (auditKept > 0)
            {
                Log.Warning(
                    "Conversion kept {AuditKeptChunks} chunk(s) at their lowest-WER take after every audited take failed synthesis verification.",
                    auditKept);
            }
            int fallbackChunks = _state.ReadStatus().FallbackChunks;
            if (fallbackChunks > 0)
            {
                Log.Warning(
                    "Conversion voiced {FallbackChunks} chunk(s) with their roles' fallback voices after {FallbackSwitches} switch(es).",
                    fallbackChunks,
                    Volatile.Read(ref _fallbackSwitches));
            }
            // Refresh before Dispose so ConversionSettled observers read the settled disk state.
            try
            {
                RefreshRecoveryOffers();
            }
            catch (Exception refreshFailure)
            {
                Log.Error(refreshFailure, "Refreshing recovery offers after a conversion attempt failed.");
            }
            finally
            {
                // Dispose settles the run once and raises ConversionSettled after the status is final.
                scope.Dispose();
            }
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
        ConversionStatus beforeCleaning = _state.ReadStatus();
        if (beforeCleaning.Phase == ConversionPhase.CleanupPending)
            LogPhaseExit(ConversionPhase.CleanupPending, beforeCleaning);
        SetConversionPhase(ConversionPhase.Cleaning, ConversionStage.Cleanup, failure: null);
        LogPhaseEnter(ConversionPhase.Cleaning, _state.ReadStatus());
        progress?.Report(new ConversionProgress("cleaning", cleanup.TotalChunks, cleanup.TotalChunks));
        // The delete itself is never cancelled: a half-deleted tree only leaves residue the next
        // attempt has to remove anyway, and the committed outputs are already final.
        await Task.Run(() => ConversionCleanup.Run(cleanup.Tree, _workspace.WorkParent), CancellationToken.None)
            .ConfigureAwait(false);
        LogPhaseExit(ConversionPhase.Cleaning, _state.ReadStatus());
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
    /// Runs one frozen conversion and writes every report of it into the live status. The runner
    /// receives the attempt's one precomputed plan and owns the recovery record, the synthesis,
    /// the export, the finalization, and the cleanup; this workflow maps each report to the status
    /// and the screen's progress, and only completes the book once the runner has removed the
    /// conversion's work tree, so a failure leaves the offer in place.
    /// </summary>
    private async Task RunFrozenConversionAsync(
        FrozenAttempt attempt,
        FrozenRunContext context,
        PartPlan plan,
        IProgress<ConversionProgress>? progress)
    {
        FrozenConversionOutcome outcome = await new FrozenConversionRunner(attempt, context, plan)
            .RunAsync()
            .ConfigureAwait(false);
        LogPhaseExit(ConversionPhase.Cleaning, _state.ReadStatus());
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
        ConversionPhase previousPhase = _state.ReadStatus().Phase;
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
            if (update.FallbackChange is { } fallbackChange)
            {
                next = fallbackChange.Recovered
                    ? next with
                    {
                        FallbackRecoveries = [.. next.FallbackRecoveries, fallbackChange.Role],
                    }
                    : next with
                    {
                        FallbackSwitches =
                        [
                            .. next.FallbackSwitches,
                            new ConversionFallbackSwitch(
                                fallbackChange.Role,
                                fallbackChange.Fallback.VoiceId,
                                fallbackChange.Fallback.Provider),
                        ],
                    };
            }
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
            if (update.AuditKeptChunk is { } auditKept)
                next = next with { AuditKeptChunks = [.. next.AuditKeptChunks, auditKept] };
            if (update.SynthesisSettled is { } settled)
                facts.ConversionSynthesisSettled = settled;
            facts.ConversionStatus = next;
            return next;
        });
        if (update.Phase is { } nextPhase && nextPhase != previousPhase && TracesLifecyclePhase(nextPhase))
        {
            if (TracesLifecyclePhase(previousPhase))
                LogPhaseExit(previousPhase, status);
            LogPhaseEnter(nextPhase, status);
        }
        if (update.PopKeptChunk is { } chunkId)
        {
            Interlocked.Increment(ref _popKeptChunks);
            Log.Debug(
                "Chunk {ChunkId} kept its best playable attempt, which still carried a quality defect.",
                chunkId);
        }
        if (update.AuditKeptChunk is { } auditKeptLabel)
        {
            Interlocked.Increment(ref _auditKeptChunks);
            Log.Debug(
                "{AuditKeptChunk} kept its lowest-WER take after every audited take failed synthesis verification.",
                auditKeptLabel);
        }
        if (update.FallbackChange is { Recovered: false })
            Interlocked.Increment(ref _fallbackSwitches);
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

    /// <summary>A phase whose entry and exit the run traces between its start and completion lines.</summary>
    private static bool TracesLifecyclePhase(ConversionPhase phase) => phase is
        ConversionPhase.Synthesizing
        or ConversionPhase.Exporting
        or ConversionPhase.Finalizing
        or ConversionPhase.Finalized
        or ConversionPhase.Cleaning
        or ConversionPhase.CleanupPending;

    private void LogAttemptStart(ConversionAttemptMode mode, ConversionAttempt attempt, PartPlan? plan)
    {
        switch (attempt)
        {
            case ConversionAttempt.Run run:
                ConversionSnapshot snapshot = run.Attempt.Snapshot;
                string providers = string.Join(
                    ", ",
                    run.Attempt.Identity.Providers.Select(provider =>
                        $"{provider.ProviderId} package {provider.PackageRevision} "
                        + $"runtime {provider.RuntimeRevision} device {provider.Device ?? "unspecified"}"));
                Log.Information(
                    "Conversion {ConversionEvent}: {Mode} {ConversionId} ({BookStem}), "
                    + "{CommittedChunks}/{TotalChunks} chunks, {TotalParts} parts, "
                    + "analysis model {AnalysisModel}, providers {Providers}, "
                    + "policy {OutputPolicy}, work {WorkRoot}, output {OutputFolder} under {BooksParent}.",
                    "attempt-start",
                    ModeName(mode),
                    snapshot.ConversionId,
                    snapshot.Book.BookStem,
                    run.Attempt.Baseline.Entries.Count,
                    snapshot.Chunks.Count,
                    plan?.TotalParts
                        ?? throw new InvalidOperationException("A frozen run was admitted without a part plan."),
                    snapshot.Revisions.Model,
                    providers,
                    DescribePolicy(snapshot.OutputPolicy),
                    run.Attempt.Tree.Root,
                    BookOutput.DirectoryFor(_workspace.BooksParent, snapshot.Book.BookStem, snapshot.ConversionId),
                    _workspace.BooksParent);
                break;
            case ConversionAttempt.Cleanup cleanup:
                Log.Information(
                    "Conversion {ConversionEvent}: {Mode} {ConversionId} ({BookStem}), "
                    + "{CommittedChunks}/{TotalChunks} chunks, {TotalParts} parts, "
                    + "work {WorkRoot}, output {OutputFolder} under {BooksParent}.",
                    "attempt-start",
                    ModeName(mode),
                    cleanup.Tree.ConversionId,
                    cleanup.BookStem,
                    cleanup.CommittedChunks,
                    cleanup.TotalChunks,
                    cleanup.FinalParts,
                    cleanup.Tree.Root,
                    BookOutput.DirectoryFor(_workspace.BooksParent, cleanup.BookStem, cleanup.Tree.ConversionId),
                    _workspace.BooksParent);
                break;
        }
    }

    private void LogAttemptComplete(ConversionAttempt attempt, Stopwatch elapsed)
    {
        ConversionStatus status = _state.ReadStatus();
        string outputFolder = attempt switch
        {
            ConversionAttempt.Run run => status.OutputFolder
                ?? BookOutput.DirectoryFor(
                    _workspace.BooksParent, run.Attempt.Snapshot.Book.BookStem, run.Attempt.Snapshot.ConversionId),
            ConversionAttempt.Cleanup cleanup => BookOutput.DirectoryFor(
                _workspace.BooksParent, cleanup.BookStem, cleanup.Tree.ConversionId),
            _ => "",
        };
        Log.Information(
            "Conversion {ConversionEvent}: {ConversionId} completed in {ElapsedMs} ms, "
            + "{CompletedChunks}/{TotalChunks} chunks, {CompletedParts}/{TotalParts} parts, "
            + "output {OutputFolder}.",
            "attempt-complete",
            ConversionIdOf(attempt),
            elapsed.ElapsedMilliseconds,
            status.CompletedChunks,
            status.TotalChunks,
            status.CompletedParts,
            status.TotalParts,
            outputFolder);
    }

    private static void LogAttemptCancelled(ConversionAttempt attempt, ConversionStatus status) =>
        Log.Information(
            "Conversion {ConversionEvent}: {ConversionId} cancelled with {CompletedChunks}/{TotalChunks} chunks, "
            + "{CompletedParts}/{TotalParts} parts committed.",
            "attempt-cancelled",
            ConversionIdOf(attempt),
            status.CompletedChunks,
            status.TotalChunks,
            status.CompletedParts,
            status.TotalParts);

    private static void LogPhaseEnter(ConversionPhase phase, ConversionStatus status) =>
        Log.Information(
            "Conversion {ConversionEvent}: phase {Phase} entered at {CompletedChunks}/{TotalChunks} chunks, "
            + "{CompletedParts}/{TotalParts} parts.",
            "phase-enter",
            phase.ToString(),
            status.CompletedChunks,
            status.TotalChunks,
            status.CompletedParts,
            status.TotalParts);

    private static void LogPhaseExit(ConversionPhase phase, ConversionStatus status) =>
        Log.Information(
            "Conversion {ConversionEvent}: phase {Phase} exited at {CompletedChunks}/{TotalChunks} chunks, "
            + "{CompletedParts}/{TotalParts} parts.",
            "phase-exit",
            phase.ToString(),
            status.CompletedChunks,
            status.TotalChunks,
            status.CompletedParts,
            status.TotalParts);

    private static string ConversionIdOf(ConversionAttempt attempt) => attempt switch
    {
        ConversionAttempt.Run run => run.Attempt.Snapshot.ConversionId,
        ConversionAttempt.Cleanup cleanup => cleanup.Tree.ConversionId,
        _ => "",
    };

    private static string ModeName(ConversionAttemptMode mode) => mode switch
    {
        ConversionAttemptMode.Fresh => "fresh",
        ConversionAttemptMode.Resume => "resume",
        ConversionAttemptMode.Cleanup => "cleanup",
        _ => "unknown",
    };

    private static string DescribePolicy(OutputPolicy policy) =>
        $"{policy.Container} {policy.RateControl} {policy.NominalBitrateBps} bps, "
        + $"compression {policy.CompressionLevel}, "
        + $"gaps {policy.SentenceGapMs}/{policy.ParagraphGapMs}/{policy.ChapterGapMs} ms, "
        + $"naming {policy.NamingScheme} width {policy.NamingWidth}";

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
            LogPhaseEnter(ConversionPhase.CleanupPending, _state.ReadStatus());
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
