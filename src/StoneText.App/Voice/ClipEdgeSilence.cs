namespace StoneText.App.Voice;

/// <summary>
/// Rewrites a mono 16-bit clip so both edges hold exactly 300 ms of digital silence: detection
/// uses the -40 dBFS peak (an absolute sample at or below 327 is quiet), over-long edges are
/// trimmed, short edges are zero-padded, and the interior samples copy verbatim. A 128-sample
/// linear fade guards a padding junction only when the speech sample it meets is above the
/// threshold, which is the click the pad would otherwise create. An all-quiet clip, or one whose
/// trimmed speech core would fall below 0.5 s, is left untouched so the save never fails on it.
/// The module is pure and has no ambient state, so the caller owns the file read, the rewrite,
/// and the warning. The behavior ports the one-off local-voice backfill exactly, so saved clips
/// and backfilled clips share the same edges (ADR-0068).
/// </summary>
internal static class ClipEdgeSilence
{
    /// <summary>The digital silence held at each edge.</summary>
    internal const double KeepSeconds = 0.3;

    /// <summary>An absolute 16-bit sample at or below this value is quiet: -40 dBFS peak.</summary>
    internal const int Threshold = 327;

    /// <summary>The length of the linear fade that guards a padding junction.</summary>
    internal const int FadeSamples = 128;

    /// <summary>A clip whose trimmed core falls below this length is unprocessable.</summary>
    internal const double MinCoreSeconds = 0.5;

    /// <summary>
    /// Returns the rewritten samples plus whether a fade ran and whether the clip was skipped.
    /// A skipped clip returns the input unchanged, and
    /// <see cref="ClipEdgeSilenceResult.SkipReason"/> says why, so the caller can save the clip
    /// un-normalized with a warning instead of failing the save.
    /// </summary>
    internal static ClipEdgeSilenceResult Normalize(short[] pcm, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        int length = pcm.Length;
        int target = (int)(sampleRate * KeepSeconds);

        int lead = 0;
        while (lead < length && Math.Abs((int)pcm[lead]) <= Threshold)
            lead++;
        int trail = 0;
        while (trail < length - lead && Math.Abs((int)pcm[length - 1 - trail]) <= Threshold)
            trail++;

        if (lead + trail >= length)
            return Skip(pcm, "all-quiet");
        if (target <= lead && lead <= target + FadeSamples
            && target <= trail && trail <= target + FadeSamples)
        {
            // The edges already sit inside the slack this module's own fade can leave, so a
            // second pass must not shift them again.
            return Skip(pcm, "already-normalized");
        }

        int start = lead > target ? lead - target : 0;
        int end = trail > target ? length - (trail - target) : length;
        if (end - start < MinCoreSeconds * sampleRate)
            return Skip(pcm, "speech-core-under-0.5s");

        short[] core = pcm[start..end];
        bool faded = false;
        if (lead < target && Math.Abs((int)core[0]) > Threshold)
        {
            Fade(core, reverse: false);
            faded = true;
        }
        if (trail < target && Math.Abs((int)core[^1]) > Threshold)
        {
            Fade(core, reverse: true);
            faded = true;
        }

        int padLeft = lead < target ? target - lead : 0;
        int padRight = trail < target ? target - trail : 0;
        short[] normalized = new short[padLeft + core.Length + padRight];
        core.CopyTo(normalized, padLeft);
        return new ClipEdgeSilenceResult(normalized, faded, Skipped: false, SkipReason: null);
    }

    /// <summary>
    /// Multiplies the first or the last <see cref="FadeSamples"/> samples by a linear ramp that
    /// reaches zero at the padded end. The length guard keeps the ramp inside a core that is
    /// shorter than the fade.
    /// </summary>
    private static void Fade(short[] core, bool reverse)
    {
        int count = Math.Min(FadeSamples, core.Length);
        for (int index = 0; index < count; index++)
        {
            double gain = reverse
                ? (count - 1 - index) / (double)count
                : index / (double)count;
            int position = reverse ? core.Length - count + index : index;
            core[position] = (short)Math.Round(core[position] * gain);
        }
    }

    private static ClipEdgeSilenceResult Skip(short[] pcm, string reason) =>
        new(pcm, Faded: false, Skipped: true, SkipReason: reason);
}

/// <summary>
/// The rewrite outcome. <see cref="Samples"/> is the input array itself when the clip is skipped.
/// </summary>
internal sealed record ClipEdgeSilenceResult(short[] Samples, bool Faded, bool Skipped, string? SkipReason);
