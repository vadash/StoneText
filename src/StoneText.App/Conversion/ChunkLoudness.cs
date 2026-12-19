namespace StoneText.App.Conversion;

/// <summary>
/// The loudness of one committed chunk's decoded mono PCM: the gated active-speech RMS in dBFS,
/// the peak in dBFS, and the span between the first and last sample above -42 dBFS peak. Every
/// nullable field is null when the audio has no speech content to measure.
/// </summary>
internal sealed record ChunkLoudnessResult(
    double? ActiveRmsDbfs,
    double? PeakDbfs,
    double? ActiveDurationSeconds);

/// <summary>
/// The pure per-chunk loudness measurement and linear leveling rule: the commit gate reuses the
/// samples it already decoded for the native pop scan, and the export run turns those measurements
/// into one gain per source before concatenation. Two speech gates ignore silence and weak
/// background: frames below -45 dBFS, then frames more than 10 dB below the ungated mean, so the
/// measured RMS follows the active speech a listener hears.
/// </summary>
internal static class ChunkLoudness
{
    internal const double FrameSeconds = 0.050;

    internal const double GateFloorDbfs = -45.0;

    internal const double GateWindowDb = 10.0;

    internal const double ActivePeakDbfs = -42.0;

    internal const double TargetActiveRmsDbfs = -20.0;

    internal const double MinimumGainDb = -12.0;

    internal const double MaximumGainDb = 12.0;

    internal const double PeakCeilingDbfs = -1.5;

    private static readonly double ActivePeakLinear = Math.Pow(10.0, ActivePeakDbfs / 20.0);

    /// <summary>
    /// Measures one decoded mono 16-bit buffer. The final partial frame participates when it holds
    /// at least one sample. A buffer with no frame above the floor has no active speech RMS.
    /// </summary>
    internal static ChunkLoudnessResult Measure(short[] samples, int sampleRateHz)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRateHz);
        if (samples.Length == 0)
            return new ChunkLoudnessResult(null, null, null);

        double peak = 0.0;
        int firstActive = -1;
        int lastActive = -1;
        for (int index = 0; index < samples.Length; index++)
        {
            int magnitude = Math.Abs((int)samples[index]);
            double normalized = magnitude / 32768.0;
            if (normalized > peak)
                peak = normalized;
            if (normalized >= ActivePeakLinear)
            {
                if (firstActive < 0)
                    firstActive = index;
                lastActive = index;
            }
        }

        double? peakDbfs = peak > 0.0 ? 20.0 * Math.Log10(peak) : null;
        double? activeDurationSeconds = firstActive < 0
            ? null
            : (lastActive - firstActive + 1) / (double)sampleRateHz;

        int frameSamples = Math.Max(1, (int)Math.Round(sampleRateHz * FrameSeconds));
        var gatedMeanSquares = new List<double>();
        for (int start = 0; start < samples.Length; start += frameSamples)
        {
            int count = Math.Min(frameSamples, samples.Length - start);
            double sum = 0.0;
            for (int index = start; index < start + count; index++)
            {
                double sample = samples[index] / 32768.0;
                sum += sample * sample;
            }
            double meanSquare = sum / count;
            double frameDbfs = meanSquare > 0.0 ? 10.0 * Math.Log10(meanSquare) : double.NegativeInfinity;
            if (frameDbfs >= GateFloorDbfs)
                gatedMeanSquares.Add(meanSquare);
        }

        double? activeRmsDbfs = null;
        if (gatedMeanSquares.Count > 0)
        {
            double ungatedMeanSquare = gatedMeanSquares.Sum() / gatedMeanSquares.Count;
            double ungatedMeanDbfs = 10.0 * Math.Log10(ungatedMeanSquare);
            double activeMeanSquareSum = 0.0;
            int activeFrames = 0;
            foreach (double meanSquare in gatedMeanSquares)
            {
                double frameDbfs = 10.0 * Math.Log10(meanSquare);
                if (frameDbfs >= ungatedMeanDbfs - GateWindowDb)
                {
                    activeMeanSquareSum += meanSquare;
                    activeFrames++;
                }
            }
            if (activeFrames > 0)
                activeRmsDbfs = 10.0 * Math.Log10(activeMeanSquareSum / activeFrames);
        }

        return new ChunkLoudnessResult(activeRmsDbfs, peakDbfs, activeDurationSeconds);
    }

    /// <summary>
    /// The linear gain that brings active speech toward -20 dBFS without raising the chunk's peak
    /// above -1.5 dBFS, clamped to [-12, +12] dB. A missing or non-finite measurement requests no
    /// gain, so an unmeasured chunk stays at its original level.
    /// </summary>
    internal static double ComputeGainDb(double? activeRmsDbfs, double? peakDbfs)
    {
        if (activeRmsDbfs is not { } active || !double.IsFinite(active))
            return 0.0;

        double gain = Math.Clamp(TargetActiveRmsDbfs - active, MinimumGainDb, MaximumGainDb);
        if (peakDbfs is { } peak && double.IsFinite(peak))
        {
            double peakBound = PeakCeilingDbfs - peak;
            gain = Math.Min(gain, peakBound);
            gain = Math.Max(gain, MinimumGainDb);
        }
        return gain;
    }
}
