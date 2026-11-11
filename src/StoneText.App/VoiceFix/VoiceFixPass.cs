namespace StoneText.App.VoiceFix;

/// <summary>
/// One sequential fix-up pass over a draft: the first loaded entry serves every block, the blocks
/// run in plan order, and each validated reply is recorded as its block lands. The draft is the
/// pass state, so a cancelled pass resumes at the first block without a validated reply.
/// Entry failover and the timed replay belong to #145; this class calls the one entry it was
/// given and nothing else, and the client never moves to another entry.
/// </summary>
internal sealed class VoiceFixPass(
    IReadOnlyList<VoiceFixEntry> entries,
    VoiceFixClient client,
    string systemPrefix,
    IReadOnlySet<string> roster,
    Action<string>? log)
{
    /// <summary>
    /// Runs the draft's remaining blocks in order and returns the same draft, now carrying every
    /// validated block. Progress reports bracket each block, so the pane can name the block being
    /// worked on and the corrections accepted so far before and after it.
    /// </summary>
    internal async Task<VoiceFixDraft> RunAsync(
        VoiceFixDraft draft, IProgress<VoiceFixProgress>? progress, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(draft);
        // The first loaded entry only: failover order and the replay belong to #145.
        VoiceFixEntry entry = entries[0];
        while (true)
        {
            int index = draft.ResumeBlockIndex;
            if (index < 0)
                return draft;
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(draft.Progress(VoiceFixPassPhase.Running, entry.Name));
            VoiceFixPlannedBlock block = draft.Blocks[index];
            VoiceFixOutcome outcome = await client.FixBlockAsync(
                entry,
                systemPrefix,
                block.UserBlock,
                roster,
                block.Name,
                log,
                cancellation).ConfigureAwait(false);
            draft.Record(index, outcome.Corrections);
            progress?.Report(draft.Progress(VoiceFixPassPhase.Running, entry.Name));
        }
    }
}
