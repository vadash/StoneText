namespace StoneText.App.Conversion;

/// <summary>
/// The native pop detector: an isolated full-scale transient inside an otherwise quiet window,
/// which is the shape a provider's own audio occasionally carries. A pop is a sample at or above
/// the peak threshold whose surrounding window stays quiet, whose few loud samples concentrate
/// around the candidate, and whose energy stays low — a plosive or a loud passage keeps the window
/// loud and never reads as a pop. The windows are seconds, so any sample rate scans the same
/// audio the same way, and hits closer than the merge span report once.
/// The module is pure: it reads a decoded buffer and returns the pop times in seconds, so the
/// commit gate owns the decode and the run owns the reaction.
/// </summary>
internal static class NativePopDetector
{
    /// <summary>A sample this loud is a pop candidate; ordinary speech peaks far below it.</summary>
    internal const int PopPeak = 15000;

    /// <summary>A sample this loud counts as loud when the window's concentration is measured.</summary>
    internal const int LoudPeak = 2000;

    /// <summary>The half-width of the window scanned around a candidate.</summary>
    internal const double WindowSeconds = 0.100;

    /// <summary>The most of the window the loud samples may occupy for a pop.</summary>
    internal const double LoudFractionMax = 0.10;

    /// <summary>The most root-mean-square energy the window may carry for a pop.</summary>
    internal const double RmsMax = 6000;

    /// <summary>The half-width of the core the loud samples must concentrate in.</summary>
    internal const double CoreSeconds = 0.020;

    /// <summary>The least share of the window's loud samples the core must hold.</summary>
    internal const double CoreFractionMin = 0.90;

    /// <summary>Hits closer than this report as one pop, because a transient spans a few samples.</summary>
    internal const double MergeSeconds = 0.5;

    /// <summary>
    /// Scans one decoded mono 16-bit buffer and returns the pop times in ascending order, in
    /// seconds from the buffer's start. A pop whose neighbouring hit sits closer than
    /// <see cref="MergeSeconds"/> is reported once, at the earlier time.
    /// </summary>
    internal static IReadOnlyList<double> Scan(short[] pcm, int sampleRateHz)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRateHz);
        if (pcm.Length == 0)
            return [];

        List<int> candidates = [];
        for (int index = 0; index < pcm.Length; index++)
        {
            if (Math.Abs((int)pcm[index]) >= PopPeak)
                candidates.Add(index);
        }
        if (candidates.Count == 0)
            return [];

        // One candidate scan is not enough to find a pop: the window around a lone transient holds
        // thousands of samples, and a loud recording can carry thousands of candidates. Both
        // prefixes make every window question a subtraction, so a scan stays linear in the buffer.
        long[] loudPrefix = new long[pcm.Length + 1];
        long[] energyPrefix = new long[pcm.Length + 1];
        for (int index = 0; index < pcm.Length; index++)
        {
            int sample = pcm[index];
            loudPrefix[index + 1] = loudPrefix[index] + (Math.Abs(sample) >= LoudPeak ? 1 : 0);
            energyPrefix[index + 1] = energyPrefix[index] + ((long)sample * sample);
        }

        int halfWindow = Math.Max(1, (int)Math.Round(WindowSeconds * sampleRateHz));
        int core = Math.Max(1, (int)Math.Round(CoreSeconds * sampleRateHz));
        int merge = Math.Max(1, (int)Math.Round(MergeSeconds * sampleRateHz));
        List<double> hits = [];
        int lastKept = -1;
        foreach (int candidate in candidates)
        {
            if (lastKept >= 0 && candidate - lastKept < merge)
                continue;
            int start = Math.Max(0, candidate - halfWindow);
            int end = Math.Min(pcm.Length, candidate + halfWindow + 1);
            long loud = loudPrefix[end] - loudPrefix[start];
            if (loud > LoudFractionMax * (end - start))
                continue;
            long energy = energyPrefix[end] - energyPrefix[start];
            if (Math.Sqrt(energy / (double)(end - start)) > RmsMax)
                continue;
            int coreStart = Math.Max(0, candidate - core);
            int coreEnd = Math.Min(pcm.Length, candidate + core + 1);
            long loudInCore = loudPrefix[coreEnd] - loudPrefix[coreStart];
            if (loudInCore < CoreFractionMin * loud)
                continue;
            hits.Add(candidate / (double)sampleRateHz);
            lastKept = candidate;
        }
        return hits;
    }
}
