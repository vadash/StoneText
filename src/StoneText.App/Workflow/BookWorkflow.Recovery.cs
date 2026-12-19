using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Recovery offers, discard, and the snapshot restore that reopens a partially converted book.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Discards the offered unfinished conversion's owned work tree. It removes only the remaining
    /// owned working data — never the committed final audio, the two metadata copies, the source
    /// EPUB, custom voices, or other books — and never follows a reparse point. The in-session book
    /// state resets to an unimported idle state on success, which clears any earlier failure. A
    /// failed delete records its line in the status without changing the phase, so the offer and
    /// its import block stay in place, and propagates a
    /// <see cref="ConversionCleanupException"/> when the cleanup itself reported one.
    /// </summary>
    public void DiscardUnfinishedConversion()
    {
        BookSnapshot book = ReadSnapshot();
        if (book.ConversionInFlight)
        {
            throw Refusal(
                "A conversion run is already active; one conversion may run at a time.");
        }
        UnfinishedConversion work = book.Unfinished
            ?? throw Refusal("There is no unfinished conversion to discard.");
        try
        {
            ConversionCleanup.Run(work.Tree, _workspace.WorkParent);
            IReadOnlyList<UnfinishedConversion> remaining = [];
            _state.Update(facts =>
            {
                ResetBookStateCore(facts);
                remaining = RecoveryDiscovery.Discover(_workspace.WorkParent);
                PublishRecoveryCore(facts, remaining);
            });
            Log.Information(
                "Recovery {BookEvent}: discarded {ConversionId} at {TreeRoot}.",
                "recovery-discard",
                work.ConversionId,
                work.Tree.Root);
            LogRecoveryDiscovery(remaining);
        }
        catch (ConversionCleanupException failure)
        {
            Log.Error(failure, "Discarding the unfinished conversion failed at {Stage}.", ConversionStage.Cleanup);
            RecordDiscardFailure(ConversionFailureKind.DiscardReported, failure.Message);
            throw;
        }
        catch (Exception unexpected)
        {
            Log.Error(unexpected, "Discarding the unfinished conversion failed at {Stage}.", ConversionStage.Cleanup);
            RecordDiscardFailure(ConversionFailureKind.DiscardStopped, unexpected.Message);
            throw;
        }
    }

    /// <summary>
    /// Re-discoveries the unfinished conversions under the work parent and publishes the newest
    /// as the offer. Discovery is disk work and runs outside the book gate; the published result is
    /// one write under it, so a reader never pairs an offer with a book state that disagrees.
    /// </summary>
    private void RefreshRecoveryOffers()
    {
        IReadOnlyList<UnfinishedConversion> candidates = RecoveryDiscovery.Discover(_workspace.WorkParent);
        _state.Update(facts =>
        {
            PublishRecoveryCore(facts, candidates);
        });
        LogRecoveryDiscovery(candidates);
    }

    private void LogRecoveryDiscovery(IReadOnlyList<UnfinishedConversion> candidates)
    {
        if (candidates.Count == 0)
        {
            Log.Information(
                "Recovery {BookEvent}: no unfinished conversion under {WorkParent}.",
                "recovery-discover-none",
                _workspace.WorkParent);
            return;
        }
        UnfinishedConversion chosen = candidates[0];
        Log.Information(
            "Recovery {BookEvent}: {CandidateCount} candidate(s); chose {ConversionId} ({BookStem}) at {TreeRoot}.",
            "recovery-discover",
            candidates.Count,
            chosen.ConversionId,
            chosen.BookStem,
            chosen.Tree.Root);
    }

    /// <summary>The offer publication itself, called with the book state's gate held.</summary>
    private static void PublishRecoveryCore(BookFacts facts, IReadOnlyList<UnfinishedConversion> candidates) =>
        facts.UnfinishedWork = candidates.Count == 0 ? null : candidates[0];

    /// <summary>
    /// Restores the committed review rows of the newest conversion work tree when no unfinished
    /// conversion is offered. Only the analysis lands: the cast stays empty at round zero, no
    /// assignment is carried, and nothing imports, casts, or converts by itself. A missing or
    /// unreadable checkpoint restores nothing.
    /// </summary>
    private void RestoreAnalysisCheckpoint()
    {
        if (AnalysisCheckpointStore.LoadNewest(_workspace.WorkParent) is not { } restored)
            return;
        _state.Update(facts => facts.Analysis = restored);
        Log.Information(
            "Analysis {BookEvent}: restored {Characters} review rows from the newest conversion checkpoint.",
            "analysis-checkpoint-restored",
            restored.Characters.Count);
    }

    private void RestoreFromSnapshot(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        CarryOverReview? carryOverReview = CarryOverReviewStore.Load(record.Tree);
        _state.Update(facts =>
        {
            facts.ConversionStarted = true;
            facts.Import = ConversionRecovery.RestoreImport(record);
            facts.Analysis = null;
            facts.RestoredCharacters = snapshot.Characters;
            facts.Assignments.Clear();
            foreach (SnapshotAssignment assignment in snapshot.Assignments)
            {
                facts.Assignments[assignment.Role] = new CastAssignment(
                    new VoiceReference(assignment.Provider, assignment.VoiceId),
                    string.Equals(assignment.Provenance, "manual", StringComparison.Ordinal)
                        ? VoiceProvenance.Manual
                        : VoiceProvenance.Automatic,
                    assignment.Speed);
            }
            facts.CastingNotes.Clear();
            facts.AccentSelection = new AccentSelection(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other);
            facts.CastRound = snapshot.CastRound;
            facts.CarriedCast = carryOverReview is null ? null : CarriedCast.FromReview(carryOverReview);
            facts.CarryOverReview = carryOverReview;
            facts.CarryOver = carryOverReview is null
                ? null
                : new CarryOverSource(Path.GetFileName(carryOverReview.SourcePath), [], [], carryOverReview.SourcePath);
            facts.ConversionSynthesisSettled = false;
            facts.ConversionStatus = IdleStatus() with
            {
                TotalChunks = snapshot.Chunks.Count,
                CheckpointWritten = true,
            };
        });
        Log.Information(
            "Recovery {BookEvent}: {ConversionId} restored with {CommittedChunks}/{TotalChunks} chunks, "
            + "{Parts} parts, {Characters} characters at {TreeRoot}.",
            "recovery-restore",
            snapshot.ConversionId,
            record.Recovery.Chunks.Count,
            snapshot.Chunks.Count,
            record.Recovery.Parts?.Count ?? 0,
            snapshot.Characters.Count,
            record.Tree.Root);
    }

    /// <summary>
    /// Clears the whole live book to an unimported idle state: the import, the analysis, the
    /// attached carry-over source, its pending review, the restored characters, the cast, and the conversion state.
    /// One write under the book state's gate, so a screen that is reading the book sees the state
    /// before the clear or the state after it, never a resource that has been cleared and a cast
    /// that has not.
    /// </summary>
    private void ResetBookState() => _state.Update(ResetBookStateCore);

    /// <summary>The clear itself, called with the book state's gate held.</summary>
    private void ResetBookStateCore(BookFacts facts)
    {
        facts.Import = null;
        facts.Analysis = null;
        facts.CarryOver = null;
        facts.CarriedCast = null;
        facts.CarryOverReview = null;
        facts.Assignments.Clear();
        facts.CastingNotes.Clear();
        facts.RestoredCharacters = [];
        facts.AccentSelection = new AccentSelection(Us: true, Uk: true, Other: false);
        facts.CastRound = 0;
        facts.ConversionSynthesisSettled = false;
        facts.ConversionStarted = false;
        facts.ConversionStatus = IdleStatus();
        facts.UnfinishedWork = null;
    }

    private void RequireUsableVoices(IReadOnlyList<SynthesisChunk> remaining)
    {
        _state.Update(facts =>
        {
            foreach (SynthesisChunk chunk in remaining)
            {
                facts.Assignments.TryGetValue(chunk.Role, out CastAssignment? assignment);
                VoiceReference? voice = assignment?.Voice;
                VoiceCatalogRecord? record = voice is null
                    ? null
                    : VoiceFacts.RecordFor(facts.Catalog, voice);
                if (voice is not null && record is { Available: true })
                    continue;

                string roleName = CastRolesCore(facts, facts.Analysis)
                    .FirstOrDefault(role => role.RoleKey == chunk.Role)?.DisplayName ?? chunk.Role;
                string reason = voice is null
                    ? $"{roleName} has no saved voice for synthesis."
                    : record is null
                        ? $"{roleName} has no usable voice for synthesis: {voice.VoiceId} is not in the current voice catalog."
                        : $"{roleName} has no usable voice for synthesis: {voice.VoiceId} is unavailable ({record.ProblemReason ?? "the service marks it unusable"}).";
                throw new ConversionFailedException(
                    ConversionStage.Synthesis,
                    reason + " The saved assignment stays selected; restore the voice or discard the unfinished conversion.",
                    chunk.Index,
                    chunk.ChunkId,
                    chunk.Role,
                    TtsFailureCategory.VoiceUnusable);
            }
        });
    }
}
