namespace StoneText.App.Conversion;

/// <summary>
/// The two chunk sources of one export run: the chunks an earlier attempt already committed,
/// validated before the run, and the chunks synthesis still delivers while export proceeds.
/// </summary>
internal sealed record CommittedChunkFeed(
    IReadOnlyList<CommittedChunk> Seeded,
    IAsyncEnumerable<CommittedChunk> Pending);
