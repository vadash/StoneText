using StoneText.App.Persistence;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The native pop half of the synthesis run. A chunk the commit gate refuses only because its
/// audio carries a native pop is synthesized once more with the same voice, and the second attempt
/// commits. Both attempts popping, or a regeneration that fails to synthesize while the run is not
/// stopping, keeps the first attempt, whose other checks already passed, and names the chunk on the
/// run's line so the defect a listener will hear stays visible; the run continues either way. A pop
/// is a property of the provider's audio, never a voice failure, so it never reaches the fallback
/// path.
/// </summary>
internal sealed partial class ConversionRun
{
    /// <summary>
    /// Synthesizes one chunk and commits it, regenerating once when the commit refuses the audio
    /// only for a native pop. Returns false when a stop signal arrived or a commit problem was
    /// recorded, exactly like a plain commit. Every attempt that is not committed is removed, and
    /// a commit moves its own file out of the temporary area before it returns true.
    /// </summary>
    private async Task<bool> SynthesizeAndCommitAsync(SynthesisChunk chunk)
    {
        SynthesisAttempt? attempt = await SynthesizeWithFallbackAsync(chunk).ConfigureAwait(false);
        try
        {
            try
            {
                return Commit(chunk, attempt, toleratePop: false);
            }
            catch (ConversionFailedException refusal) when (IsNativePopRefusal(refusal))
            {
                // The refused file is kept: a second pop must commit this attempt instead.
                SynthesisAttempt first = attempt;
                attempt = null;
                return await CommitRegeneratedAsync(chunk, first).ConfigureAwait(false);
            }
        }
        finally
        {
            if (attempt is not null)
                AtomicFile.DeleteQuietly(attempt.Destination);
        }
    }

    /// <summary>
    /// Commits one same-voice regeneration of a chunk whose first attempt tripped the pop gate. A
    /// second trip, or a regeneration that fails to synthesize while the run is not stopping, keeps
    /// the first attempt, which passed every other check before the gate refused it, and warns by
    /// chunk so the run never silently ships the defect. A stop or cancellation never commits the
    /// first attempt.
    /// </summary>
    private async Task<bool> CommitRegeneratedAsync(SynthesisChunk chunk, SynthesisAttempt first)
    {
        try
        {
            SynthesisAttempt retry;
            try
            {
                retry = await SynthesizeWithFallbackAsync(chunk, baseAttempt: first.AttemptIndex + 1).ConfigureAwait(false);
            }
            catch (Exception retryFailure) when (RegenerationFailureKeepsFirst(retryFailure))
            {
                return CommitKeptFirst(chunk, first);
            }
            try
            {
                return Commit(chunk, retry, toleratePop: false);
            }
            catch (ConversionFailedException secondRefusal) when (IsNativePopRefusal(secondRefusal))
            {
                return CommitKeptFirst(chunk, first);
            }
            finally
            {
                AtomicFile.DeleteQuietly(retry.Destination);
            }
        }
        finally
        {
            AtomicFile.DeleteQuietly(first.Destination);
        }
    }

    private bool RegenerationFailureKeepsFirst(Exception failure) =>
        failure is not OperationCanceledException
        && !StopRequested
        && !_cancellation.IsCancellationRequested;

    private bool CommitKeptFirst(SynthesisChunk chunk, SynthesisAttempt first)
    {
        bool committed = Commit(chunk, first, toleratePop: true);
        if (committed)
            _popKept?.Invoke(chunk.ChunkId);
        return committed;
    }

    private static bool IsNativePopRefusal(ConversionFailedException refusal) =>
        !refusal.IsMismatch && CommittedAudio.IsNativePopRepair(refusal.Reason ?? string.Empty);

    private bool Commit(SynthesisChunk chunk, SynthesisAttempt attempt, bool toleratePop) =>
        Commit(
            chunk,
            attempt.Destination,
            attempt.Section,
            attempt.Voice,
            attempt.Result,
            toleratePop);
}
