using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Recovery offers, discard, and the snapshot restore that reopens a partially converted book.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Discards the offered unfinished conversion's owned work tree. It removes only the remaining
    /// owned working data — never the committed final audio, the two metadata copies, the source
    /// EPUB, custom voices, or other books — and never follows a reparse point. The in-session book
    /// state resets to an unimported idle state, and a failed delete propagates a
    /// <see cref="ConversionCleanupException"/> that leaves the offer and its import block in place.
    /// </summary>
    public void DiscardUnfinishedConversion()
    {
        if (_workspace.IsConversionInFlight)
        {
            throw new InvalidOperationException(
                "The unfinished conversion cannot be discarded while its conversion run is in flight; cancel it first.");
        }
        UnfinishedConversion work = _unfinishedWork
            ?? throw new InvalidOperationException("There is no unfinished conversion to discard.");
        ConversionCleanup.Run(work.WorkRoot, _workspace.WorkParent);
        ResetBookState();
        RefreshRecoveryOffers();
    }

    private void RefreshRecoveryOffers()
    {
        _recoveryCandidates = RecoveryDiscovery.Discover(_workspace.WorkParent);
        if (_recoveryCandidates.Count == 0)
        {
            _unfinishedWork = null;
            _unfinishedOffer = null;
            return;
        }
        _unfinishedWork = _recoveryCandidates[0];
        _unfinishedOffer = new ConversionRecoveryOffer(
            _unfinishedWork.ConversionId,
            _unfinishedWork.BookFileName,
            _unfinishedWork.BookStem,
            _unfinishedWork.CommittedChunks,
            _unfinishedWork.TotalChunks,
            _unfinishedWork.FinalizeState,
            _unfinishedWork.CleanupProblem);
    }

    private void RestoreFromSnapshot(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        // The restored cast is published as one write: the roles (now the snapshot characters),
        // their assignments, and the notes land together, so no reader pairs a role list with the
        // previous book's assignments.
        lock (_castGate)
        {
            CurrentImport = ConversionRecovery.RestoreImport(record);
            CurrentAnalysis = null;
            CurrentCatalog = null;
            _restoredCharacters = snapshot.Characters;
            _assignments.Clear();
            foreach (SnapshotAssignment assignment in snapshot.Assignments)
            {
                _assignments[assignment.Role] = new CastAssignment(
                    new VoiceReference(assignment.Provider, assignment.VoiceId),
                    string.Equals(assignment.Provenance, "manual", StringComparison.Ordinal)
                        ? VoiceProvenance.Manual
                        : VoiceProvenance.Automatic);
            }
            _castingNotes.Clear();
            CastingAccents = new AccentSelection(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other);
        }
        _conversionCompletedChunks = 0;
        _conversionTotalChunks = snapshot.Chunks.Count;
        _conversionCompletedParts = 0;
        _conversionTotalParts = 0;
        _conversionEffectiveConcurrency = 0;
        _conversionConcurrencyCapped = false;
        _conversionSynthesisSettled = false;
        _conversionStatus = IdleStatus();
    }

    private void ResetBookState()
    {
        // The cast clears under its gate: a conversion completes on a background thread, so a
        // reader on the UI thread must observe the whole cast before the clear or none of it
        // after it, never a role list that disagrees with its assignments and readiness.
        lock (_castGate)
        {
            CurrentImport = null;
            CurrentAnalysis = null;
            CurrentCatalog = null;
            _assignments.Clear();
            _castingNotes.Clear();
            _restoredCharacters = [];
            CastingAccents = new AccentSelection(Us: true, Uk: true, Other: false);
        }
        _conversionStarted = false;
        _snapshotPath = null;
        _conversionCompletedChunks = 0;
        _conversionTotalChunks = 0;
        _conversionCompletedParts = 0;
        _conversionTotalParts = 0;
        _conversionEffectiveConcurrency = 0;
        _conversionConcurrencyCapped = false;
        _conversionSynthesisSettled = false;
        _conversionStatus = IdleStatus();
    }

    private void RequireUsableVoices(IReadOnlyList<SynthesisChunk> remaining)
    {
        lock (_castGate)
        {
            foreach (SynthesisChunk chunk in remaining)
            {
                _assignments.TryGetValue(chunk.Role, out CastAssignment? assignment);
                VoiceReference? voice = assignment?.Voice;
                VoiceCatalogRecord? record = voice is null
                    ? null
                    : CurrentCatalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
                if (voice is not null && record is { Available: true })
                    continue;

                string roleName = CastRolesCore(CurrentAnalysis)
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
        }
    }
}
