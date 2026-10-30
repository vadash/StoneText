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
        UnfinishedConversion work = _state.ReadUnfinishedWork()
            ?? throw new InvalidOperationException("There is no unfinished conversion to discard.");
        try
        {
            ConversionCleanup.Run(work.Tree, _workspace.WorkParent);
            _state.Update(facts =>
            {
                ResetBookStateCore(facts);
                PublishRecoveryCore(facts, RecoveryDiscovery.Discover(_workspace.WorkParent));
            });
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
        _state.Update(facts =>
        {
            PublishRecoveryCore(facts, candidates);
        });
    }

    /// <summary>The offer publication itself, called with the book state's gate held.</summary>
    private static void PublishRecoveryCore(BookFacts facts, IReadOnlyList<UnfinishedConversion> candidates)
    {
        facts.UnfinishedWork = candidates.Count == 0 ? null : candidates[0];
        facts.UnfinishedOffer = facts.UnfinishedWork is null
            ? null
            : new ConversionRecoveryOffer(
                facts.UnfinishedWork.ConversionId,
                facts.UnfinishedWork.BookFileName,
                facts.UnfinishedWork.BookStem,
                facts.UnfinishedWork.CommittedChunks,
                facts.UnfinishedWork.TotalChunks,
                facts.UnfinishedWork.FinalizeState,
                facts.UnfinishedWork.CleanupProblem);
    }

    private void RestoreFromSnapshot(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        _state.Update(facts =>
        {
            facts.ConversionStarted = true;
            facts.Import = ConversionRecovery.RestoreImport(record);
            facts.Analysis = null;
            facts.Catalog = null;
            facts.RestoredCharacters = snapshot.Characters;
            facts.Assignments.Clear();
            foreach (SnapshotAssignment assignment in snapshot.Assignments)
            {
                facts.Assignments[assignment.Role] = new CastAssignment(
                    new VoiceReference(assignment.Provider, assignment.VoiceId),
                    string.Equals(assignment.Provenance, "manual", StringComparison.Ordinal)
                        ? VoiceProvenance.Manual
                        : VoiceProvenance.Automatic);
            }
            facts.CastingNotes.Clear();
            facts.CastingAccents = new AccentSelection(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other);
            facts.ConversionSynthesisSettled = false;
            facts.ConversionStatus = IdleStatus() with
            {
                TotalChunks = snapshot.Chunks.Count,
                CheckpointWritten = true,
            };
        });
    }

    /// <summary>
    /// Clears the whole live book to an unimported idle state: the import, the analysis, the
    /// catalog, the restored characters, the cast, and the conversion state. One write under the
    /// book state's gate, so a screen that is reading the book sees the state before the clear or
    /// the state after it, never a resource that has been cleared and a cast that has not.
    /// </summary>
    private void ResetBookState() => _state.Update(ResetBookStateCore);

    /// <summary>The clear itself, called with the book state's gate held.</summary>
    private void ResetBookStateCore(BookFacts facts)
    {
        facts.Import = null;
        facts.Analysis = null;
        facts.Catalog = null;
        facts.CatalogRevisions.Clear();
        facts.Assignments.Clear();
        facts.CastingNotes.Clear();
        facts.RestoredCharacters = [];
        facts.CastingAccents = new AccentSelection(Us: true, Uk: true, Other: false);
        facts.ConversionSynthesisSettled = false;
        facts.ConversionStarted = false;
        facts.ConversionStatus = IdleStatus();
        facts.UnfinishedWork = null;
        facts.UnfinishedOffer = null;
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
                    : facts.Catalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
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
