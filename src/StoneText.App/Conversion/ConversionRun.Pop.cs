using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The best-of-three quality half of the synthesis run. A fresh attempt the commit gate
/// refuses only for a pop or a PCM quality defect is staged, not deleted, and the chunk is
/// synthesized again with the same voice at the next attempt index, so a provider that rotates
/// its reference clip or advances its seed per attempt gets a genuinely different take. A
/// clean attempt commits at once. When every attempt still carries a defect, the playable
/// take with the lowest defect count and maximum severity commits and warns by chunk, because
/// a minor known defect is better than failing a whole book over it. An attempt that cannot
/// be decoded is never committed: a later playable take wins over it, and a chunk whose every
/// attempt fails to decode fails instead of shipping corrupt audio. A pop or quality defect
/// is a property of the provider's audio, never a voice failure, so it never reaches the
/// fallback path as a quality verdict; the fallback inside one synthesis call still applies
/// to provider failures as before.
/// </summary>
internal sealed partial class ConversionRun
{
    private const int MaxQualityAttempts = 3;

    /// <summary>
    /// One playable defective take held until the winner is chosen: the attempt, its quality
    /// verdict with the facts a tolerated commit needs, and its position in the attempt order.
    /// </summary>
    private sealed record StagedAttempt(
        SynthesisAttempt Attempt,
        CommittedAudioVerdict.Repair Repair,
        int Sequence);

    /// <summary>
    /// Synthesizes one chunk and commits the best of up to three quality attempts. Returns
    /// false when a stop signal arrived or a commit problem was recorded, exactly like a plain
    /// commit. Every staged take that does not win is removed, and a commit moves its own file
    /// out of the temporary area before it returns true.
    /// </summary>
    private async Task<bool> SynthesizeAndCommitAsync(SynthesisChunk chunk)
    {
        List<StagedAttempt> staged = [];
        SynthesisAttempt? attempt = null;
        string? decodeFailure = null;
        int nextAttemptIndex = 0;
        try
        {
            for (int sequence = 0; sequence < MaxQualityAttempts; sequence++)
            {
                try
                {
                    attempt = await SynthesizeWithFallbackAsync(chunk, baseAttempt: nextAttemptIndex)
                        .ConfigureAwait(false);
                }
                catch (Exception failure) when (RegenerationFailureKeepsFirst(failure))
                {
                    // A regeneration that cannot synthesize keeps the best staged take. With no
                    // staged take nothing playable exists to keep, so the failure stands.
                    if (staged.Count == 0)
                        throw;
                    break;
                }

                nextAttemptIndex = attempt.AttemptIndex + 1;
                CommittedAudioVerdict verdict = VerifyAttempt(chunk, attempt);
                if (verdict is CommittedAudioVerdict.Accepted accepted)
                {
                    return CommitAccepted(
                        chunk,
                        attempt.Destination,
                        attempt.Section,
                        attempt.Voice,
                        accepted.Facts,
                        qualityRetried: sequence > 0 || staged.Count > 0,
                        attemptIndex: attempt.AttemptIndex);
                }

                if (verdict is CommittedAudioVerdict.Repair { Playable: false } unplayable)
                {
                    decodeFailure = unplayable.Reason;
                    AtomicFile.DeleteQuietly(attempt.Destination);
                    attempt = null;
                    continue;
                }

                if (verdict is CommittedAudioVerdict.Repair { Facts: { } } defective)
                {
                    staged.Add(new StagedAttempt(attempt, defective, sequence));
                    attempt = null;
                    continue;
                }

                AtomicFile.DeleteQuietly(attempt.Destination);
                attempt = null;
                throw CommitFailure(verdict, chunk);
            }

            if (staged.Count > 0)
                return CommitBestStaged(chunk, staged, Math.Max(0, nextAttemptIndex - 1));

            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                decodeFailure ?? $"The audio for {chunk.ChunkId} could not be decoded.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                TtsFailureCategory.Synthesis);
        }
        finally
        {
            if (attempt is not null)
                AtomicFile.DeleteQuietly(attempt.Destination);
            foreach (StagedAttempt candidate in staged)
                AtomicFile.DeleteQuietly(candidate.Attempt.Destination);
        }
    }

    /// <summary>
    /// Commits the staged playable take with the lowest defect count, then the lowest maximum
    /// severity, then the earliest attempt. The facts come from the verdict that staged the
    /// take, so committing it decodes nothing again. A stop during the commit never warns.
    /// </summary>
    private bool CommitBestStaged(
        SynthesisChunk chunk, IReadOnlyList<StagedAttempt> staged, int lastConsumedAttemptIndex)
    {
        StagedAttempt best = staged
            .OrderBy(candidate => candidate.Repair.DefectCount)
            .ThenBy(candidate => candidate.Repair.MaxSeverity)
            .ThenBy(candidate => candidate.Sequence)
            .First();
        bool committed = CommitAccepted(
            chunk,
            best.Attempt.Destination,
            best.Attempt.Section,
            best.Attempt.Voice,
            best.Repair.Facts!,
            qualityRetried: true,
            attemptIndex: lastConsumedAttemptIndex);
        if (committed)
            _popKept?.Invoke(chunk.ChunkId);
        return committed;
    }

    private bool RegenerationFailureKeepsFirst(Exception failure) =>
        failure is not OperationCanceledException
        && !StopRequested
        && !_cancellation.IsCancellationRequested;
}
