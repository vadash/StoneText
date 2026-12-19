namespace StoneText.App.Conversion;

/// <summary>One way a fresh chunk's decoded PCM can fail the commit quality gates.</summary>
internal enum ChunkAudioDefectKind
{
    Silence,
    SpeakingRateTooFast,
    SpeakingRateTooSlow,
    SustainedClipping,
    DcOffset,
    NativePop,
}

/// <summary>
/// One PCM quality defect with a severity in (0, 1]. Severity only ranks takes against each
/// other: the retry loop prefers fewer defects first, then the lower maximum severity.
/// </summary>
internal sealed record ChunkAudioDefect(ChunkAudioDefectKind Kind, double Severity, string Reason);

/// <summary>
/// The quality outcome for one decoded chunk: every defect found and the measured speaking
/// rate in speakable characters per active speech second. The rate is exposed even when the
/// chunk is too short for the rate gate, so later stages can reuse the measurement without
/// decoding the audio again.
/// </summary>
internal sealed record ChunkAudioQualityReport(
    IReadOnlyList<ChunkAudioDefect> Defects,
    double? SpeakingRateCharsPerSecond)
{
    internal int DefectCount => Defects.Count;

    internal double MaxSeverity => Defects.Count == 0 ? 0.0 : Defects.Max(defect => defect.Severity);
}

/// <summary>
/// The pure per-chunk PCM quality gates. The caller passes the one decoded buffer it already
/// holds for the native pop scan and the loudness measurement, plus that loudness result and
/// the pop times, so the gates cost no extra decode and no extra process. A chunk with fewer
/// than three letters is never judged silent, and a chunk with fewer than thirty speakable
/// characters never triggers the speaking-rate gate, because short interjections legitimately
/// speak faster or slower than a sentence.
/// </summary>
internal static class ChunkAudioQuality
{
    internal const int SilenceMinLetters = 3;

    internal const double SilenceActiveRmsDbfs = -52.0;

    internal const double SilenceActiveFrameFractionMin = 0.10;

    internal const int SpeakingRateMinSpeakableChars = 30;

    internal const double SpeakingRateMinCharsPerSecond = 5.0;

    internal const double SpeakingRateMaxCharsPerSecond = 30.0;

    internal const int SustainedClippingMinRun = 6;

    internal const int SustainedClippingThreshold = 32760;

    internal const double DcOffsetMaxAbsMean = 1500.0;

    private const double SilenceSeverity = 1.0;

    private const double SpeakingRateSeverity = 0.7;

    private const double SustainedClippingSeverity = 0.8;

    private const double DcOffsetSeverity = 0.5;

    private const double NativePopSeverity = 0.9;

    private const double MinimumActiveSecondsForRate = 0.05;

    /// <summary>
    /// Judges one decoded mono 16-bit buffer. <paramref name="speakableText"/> is the text form
    /// the provider spoke; its letter count gates the silence check and its letter-or-digit
    /// count is the speaking-rate numerator. The active duration comes from
    /// <paramref name="loudness"/>, and a missing or tiny active duration yields no rate rather
    /// than an infinite one.
    /// </summary>
    internal static ChunkAudioQualityReport Analyze(
        short[] pcmSamples,
        int sampleRateHz,
        ChunkLoudnessResult loudness,
        string? speakableText,
        IReadOnlyList<double>? popSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(pcmSamples);
        ArgumentNullException.ThrowIfNull(loudness);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRateHz);

        int letterCount = speakableText?.Count(char.IsLetter) ?? 0;
        int speakableChars = speakableText?.Count(char.IsLetterOrDigit) ?? 0;
        double? speakingRate = null;
        if (speakableChars > 0
            && loudness.ActiveDurationSeconds is { } activeSeconds
            && activeSeconds >= MinimumActiveSecondsForRate)
        {
            speakingRate = speakableChars / activeSeconds;
        }

        List<ChunkAudioDefect> defects = [];
        if (letterCount >= SilenceMinLetters && IsSilence(pcmSamples, sampleRateHz, loudness))
        {
            defects.Add(new ChunkAudioDefect(
                ChunkAudioDefectKind.Silence,
                SilenceSeverity,
                "the audio carries no usable speech"));
        }

        if (speakableChars >= SpeakingRateMinSpeakableChars && speakingRate is { } rate)
        {
            if (rate < SpeakingRateMinCharsPerSecond)
            {
                defects.Add(new ChunkAudioDefect(
                    ChunkAudioDefectKind.SpeakingRateTooSlow,
                    SpeakingRateSeverity,
                    $"the speaking rate is {rate:0.#} characters per second, below the usable range"));
            }
            else if (rate > SpeakingRateMaxCharsPerSecond)
            {
                defects.Add(new ChunkAudioDefect(
                    ChunkAudioDefectKind.SpeakingRateTooFast,
                    SpeakingRateSeverity,
                    $"the speaking rate is {rate:0.#} characters per second, above the usable range"));
            }
        }

        if (HasSustainedClipping(pcmSamples))
        {
            defects.Add(new ChunkAudioDefect(
                ChunkAudioDefectKind.SustainedClipping,
                SustainedClippingSeverity,
                "the audio carries sustained full-scale clipping"));
        }

        if (pcmSamples.Length > 0)
        {
            long sum = 0;
            foreach (short sample in pcmSamples)
                sum += sample;
            double mean = sum / (double)pcmSamples.Length;
            if (Math.Abs(mean) > DcOffsetMaxAbsMean)
            {
                defects.Add(new ChunkAudioDefect(
                    ChunkAudioDefectKind.DcOffset,
                    DcOffsetSeverity,
                    $"the audio carries a DC offset of {mean:0}"));
            }
        }

        if (popSeconds is not null)
        {
            foreach (double popSecond in popSeconds)
            {
                defects.Add(new ChunkAudioDefect(
                    ChunkAudioDefectKind.NativePop,
                    NativePopSeverity,
                    $"the audio carries a native pop at {popSecond:0.###} s"));
            }
        }

        return new ChunkAudioQualityReport(defects, speakingRate);
    }

    private static bool IsSilence(short[] samples, int sampleRateHz, ChunkLoudnessResult loudness) =>
        loudness.ActiveRmsDbfs is null
        || loudness.ActiveRmsDbfs < SilenceActiveRmsDbfs
        || ActiveFrameFraction(samples, sampleRateHz) < SilenceActiveFrameFractionMin;

    private static double ActiveFrameFraction(short[] samples, int sampleRateHz)
    {
        if (samples.Length == 0)
            return 0.0;

        int frameSamples = Math.Max(1, (int)Math.Round(sampleRateHz * ChunkLoudness.FrameSeconds));
        int totalFrames = 0;
        int activeFrames = 0;
        for (int start = 0; start < samples.Length; start += frameSamples)
        {
            int count = Math.Min(frameSamples, samples.Length - start);
            double sumSquares = 0.0;
            for (int index = start; index < start + count; index++)
            {
                double normalized = samples[index] / 32768.0;
                sumSquares += normalized * normalized;
            }
            double meanSquare = sumSquares / count;
            double frameDbfs = meanSquare > 0.0 ? 10.0 * Math.Log10(meanSquare) : double.NegativeInfinity;
            totalFrames++;
            if (frameDbfs >= ChunkLoudness.GateFloorDbfs)
                activeFrames++;
        }
        return totalFrames == 0 ? 0.0 : activeFrames / (double)totalFrames;
    }

    private static bool HasSustainedClipping(short[] samples)
    {
        int run = 0;
        foreach (short sample in samples)
        {
            if (Math.Abs((int)sample) >= SustainedClippingThreshold)
            {
                run++;
                if (run >= SustainedClippingMinRun)
                    return true;
            }
            else
            {
                run = 0;
            }
        }
        return false;
    }
}
