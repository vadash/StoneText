using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// Chapter readiness: which chapter's audio is complete, and the queue that hands it to an export worker. A chapter is queued exactly when its last required chunk arrives or, on a resumed run, when the seeded chunks already cover it.
/// </summary>
internal sealed partial class ConversionExportRun
{
    /// <summary>Seeds the validated committed chunks of a resumed conversion before export starts.</summary>
    public void SeedCommitted(IReadOnlyList<CommittedChunk> committed)
    {
        lock (_lock)
        {
            foreach (CommittedChunk chunk in committed)
                _committed[chunk.Chunk.Index] = chunk;
        }
    }

    /// <summary>
    /// Called once per chunk commit (and once per seeded chunk). The chapter is queued exactly
    /// when its last required chunk arrives; a later chapter's audio never waits on an exported
    /// earlier one, and an earlier chapter never waits for a later chapter to finish synthesizing.
    /// </summary>
    public void ChunkCommitted(CommittedChunk chunk)
    {
        bool ready = false;
        lock (_lock)
        {
            int spine = chunk.Chunk.SpineIndex;
            if (!_chapterChunkIndices.TryGetValue(spine, out HashSet<int>? needed))
                return;
            if (!_committed.TryAdd(chunk.Chunk.Index, chunk))
                return;
            _chapterCommitted[spine] = _chapterCommitted.GetValueOrDefault(spine) + 1;
            if (_chapterCommitted[spine] == needed.Count
                && _remainingByChapter[spine].Count > 0
                && _queuedSpines.Add(spine))
            {
                _ready.Enqueue(_chaptersBySpine[spine]);
                ready = true;
            }
        }
        if (ready)
            _signal.Release();
    }

    /// <summary>The workflow calls this once when synthesis settles (success, failure, or cancel).</summary>
    public void SettleSynthesis()
    {
        lock (_lock)
            _synthesisSettled = true;
        _signal.Release(_concurrency + 1);
    }

    public void CompleteReadiness()
    {
        lock (_lock)
        {
            foreach ((int spine, HashSet<int> needed) in _chapterChunkIndices)
            {
                int committed = needed.Count(index => _committed.ContainsKey(index));
                _chapterCommitted[spine] = committed;
                if (committed == needed.Count
                    && _remainingByChapter[spine].Count > 0
                    && _queuedSpines.Add(spine))
                {
                    _ready.Enqueue(_chaptersBySpine[spine]);
                    _signal.Release();
                }
            }
        }
    }
}
