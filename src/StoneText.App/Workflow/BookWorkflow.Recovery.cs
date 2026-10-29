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
        if (ReadSnapshot().ConversionInFlight)
        {
            throw new InvalidOperationException(
                "A conversion run is already active; one conversion may run at a time.");
        }
        UnfinishedConversion work = _unfinishedWork
            ?? throw new InvalidOperationException("There is no unfinished conversion to discard.");
        try
        {
            ConversionCleanup.Run(work.Tree, _workspace.WorkParent);
            lock (_bookGate)
            {
                ResetBookStateCore();
                PublishRecoveryCore(RecoveryDiscovery.Discover(_workspace.WorkParent));
            }
        }
        catch (ConversionCleanupException failure)
        {
            RecordDiscardFailure(ConversionFailureKind.DiscardReported, failure.Message);
            throw;
        }
        catch (Exception unexpected)
        {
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
        lock (_bookGate)
            PublishRecoveryCore(candidates);
    }

    /// <summary>The offer publication itself, called with <see cref="_bookGate"/> held.</summary>
    private void PublishRecoveryCore(IReadOnlyList<UnfinishedConversion> candidates)
    {
        _unfinishedWork = candidates.Count == 0 ? null : candidates[0];
        _unfinishedOffer = _unfinishedWork is null
            ? null
            : new ConversionRecoveryOffer(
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
        lock (_bookGate)
        {
            _conversionStarted = true;
            _import = ConversionRecovery.RestoreImport(record);
            _analysis = null;
            _catalog = null;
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
            _castingAccents = new AccentSelection(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other);
            _conversionSynthesisSettled = false;
            _conversionStatus = IdleStatus() with
            {
                TotalChunks = snapshot.Chunks.Count,
                CheckpointWritten = true,
            };
        }
    }

    /// <summary>
    /// Clears the whole live book to an unimported idle state: the import, the analysis, the
    /// catalog, the restored characters, the cast, and the conversion state. One write under the
    /// book gate, so a screen that is reading the book sees the state before the clear or the
    /// state after it, never a resource that has been cleared and a cast that has not.
    /// </summary>
    private void ResetBookState()
    {
        lock (_bookGate)
            ResetBookStateCore();
    }

    /// <summary>The clear itself, called with <see cref="_bookGate"/> held.</summary>
    private void ResetBookStateCore()
    {
        _import = null;
        _analysis = null;
        _catalog = null;
        _catalogRevisions.Clear();
        _assignments.Clear();
        _castingNotes.Clear();
        _restoredCharacters = [];
        _castingAccents = new AccentSelection(Us: true, Uk: true, Other: false);
        _conversionSynthesisSettled = false;
        _conversionStarted = false;
        _conversionStatus = IdleStatus();
        _unfinishedWork = null;
        _unfinishedOffer = null;
    }

    private void RequireUsableVoices(IReadOnlyList<SynthesisChunk> remaining)
    {
        lock (_bookGate)
        {
            foreach (SynthesisChunk chunk in remaining)
            {
                _assignments.TryGetValue(chunk.Role, out CastAssignment? assignment);
                VoiceReference? voice = assignment?.Voice;
                VoiceCatalogRecord? record = voice is null
                    ? null
                    : _catalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
                if (voice is not null && record is { Available: true })
                    continue;

                string roleName = CastRolesCore(_analysis)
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
