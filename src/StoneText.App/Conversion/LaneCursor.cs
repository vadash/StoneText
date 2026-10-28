namespace StoneText.App.Conversion;

/// <summary>
/// One synthesis lane's place in the ordered chunk plan. The lane advances over the whole plan and
/// returns only the chunks it belongs to, so two lanes never claim the same chunk and neither waits
/// for the other.
/// </summary>
internal sealed class LaneCursor(
    IReadOnlyList<SynthesisChunk> chunks,
    Func<SynthesisChunk, bool> belongs,
    IReadOnlySet<int> seeded)
{
    private int _position = -1;

    /// <summary>
    /// The next index this lane synthesizes, or -1 when the lane has nothing left. A seeded index
    /// needs no request, and another lane's index is stepped over without being consumed, because
    /// only the lane it belongs to may claim it.
    /// </summary>
    public int Next()
    {
        while (true)
        {
            int index = Interlocked.Increment(ref _position);
            if (index >= chunks.Count)
                return -1;
            if (seeded.Contains(index))
                continue;
            if (!belongs(chunks[index]))
                continue;
            return index;
        }
    }
}
