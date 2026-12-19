using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The zero-cost PCM quality gates at the commit seam: silence, speaking rate, sustained
/// clipping, DC offset, and native pop findings over the one decoded buffer a fresh commit
/// already holds for the pop scan and the loudness measurement.
/// </summary>
public sealed class ChunkAudioQualityTests
{
    private const int Rate = 24000;

    [Fact]
    public void All_zero_audio_for_speech_text_is_a_silence_defect()
    {
        ChunkAudioQualityReport report = Analyze(new short[Rate], "Hello world");

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.Silence);
        Assert.Null(report.SpeakingRateCharsPerSecond);
    }

    [Fact]
    public void Audio_at_minus_sixty_dbfs_is_a_silence_defect()
    {
        ChunkAudioQualityReport report = Analyze(Tone(1.0, amplitude: 46), "Hello world");

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.Silence);
    }

    [Fact]
    public void A_tiny_active_fraction_is_a_silence_defect_even_when_the_burst_is_loud()
    {
        short[] samples = Tone(1.0);
        Array.Fill(samples, (short)0, startIndex: (int)(0.05 * Rate), count: samples.Length - (int)(0.05 * Rate));

        ChunkAudioQualityReport report = Analyze(samples, "Hello world");

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.Silence);
    }

    [Fact]
    public void Silence_does_not_gate_a_chunk_with_fewer_than_three_letters()
    {
        ChunkAudioQualityReport report = Analyze(new short[Rate], "Ah!");

        Assert.Empty(report.Defects);
    }

    [Fact]
    public void Clean_speech_tone_has_no_defects_and_exposes_its_speaking_rate()
    {
        ChunkAudioQualityReport report = Analyze(Tone(1.0), "Hello world");

        Assert.Empty(report.Defects);
        Assert.Equal(0, report.DefectCount);
        Assert.Equal(0.0, report.MaxSeverity);
        Assert.NotNull(report.SpeakingRateCharsPerSecond);
        Assert.InRange(report.SpeakingRateCharsPerSecond!.Value, 9.9, 10.1);
    }

    [Fact]
    public void Sixty_speakable_characters_in_one_second_is_too_fast()
    {
        ChunkAudioQualityReport report = Analyze(Tone(1.0), new string('a', 60));

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.SpeakingRateTooFast);
        Assert.NotNull(report.SpeakingRateCharsPerSecond);
        Assert.InRange(report.SpeakingRateCharsPerSecond!.Value, 59.9, 60.1);
    }

    [Fact]
    public void Sixty_speakable_characters_in_twenty_seconds_is_too_slow()
    {
        ChunkAudioQualityReport report = Analyze(Tone(20.0), new string('a', 60));

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.SpeakingRateTooSlow);
        Assert.NotNull(report.SpeakingRateCharsPerSecond);
        Assert.InRange(report.SpeakingRateCharsPerSecond!.Value, 2.9, 3.1);
    }

    [Fact]
    public void A_rate_of_exactly_thirty_characters_per_second_passes_the_rate_gate()
    {
        var loudness = new ChunkLoudnessResult(-20.0, -12.0, 2.0);

        ChunkAudioQualityReport report = Analyze(Tone(2.0), new string('a', 60), loudness: loudness);

        Assert.Equal(30.0, report.SpeakingRateCharsPerSecond!.Value, 9);
        Assert.DoesNotContain(
            report.Defects,
            defect => defect.Kind is ChunkAudioDefectKind.SpeakingRateTooFast or ChunkAudioDefectKind.SpeakingRateTooSlow);
    }

    [Fact]
    public void Thirty_speakable_characters_in_a_tiny_loud_burst_is_too_fast()
    {
        var loudness = new ChunkLoudnessResult(-20.0, -12.0, 0.04);

        ChunkAudioQualityReport report = Analyze(Tone(0.04), new string('a', 30), loudness: loudness);

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.SpeakingRateTooFast);
        Assert.Equal(750.0, report.SpeakingRateCharsPerSecond!.Value, 9);
    }

    [Fact]
    public void Fewer_than_thirty_speakable_characters_never_triggers_the_rate_gate()
    {
        ChunkAudioQualityReport report = Analyze(Tone(0.2), "Oh really?");

        Assert.DoesNotContain(
            report.Defects,
            defect => defect.Kind is ChunkAudioDefectKind.SpeakingRateTooFast or ChunkAudioDefectKind.SpeakingRateTooSlow);
    }

    [Fact]
    public void Five_consecutive_full_scale_samples_do_not_trigger_sustained_clipping()
    {
        ChunkAudioQualityReport report = Analyze(WithRun(Tone(1.0, amplitude: 1000), 5, short.MaxValue), "Hello world");

        Assert.DoesNotContain(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.SustainedClipping);
    }

    [Fact]
    public void Six_consecutive_full_scale_samples_trigger_sustained_clipping()
    {
        ChunkAudioQualityReport report = Analyze(WithRun(Tone(1.0, amplitude: 1000), 6, short.MinValue), "Hello world");

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.SustainedClipping);
    }

    [Fact]
    public void A_dc_offset_above_the_ceiling_is_a_defect()
    {
        ChunkAudioQualityReport report = Analyze(Tone(1.0, amplitude: 1000, offset: 1600), "Hello world");

        Assert.Contains(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.DcOffset);
    }

    [Fact]
    public void A_dc_offset_below_the_ceiling_passes()
    {
        ChunkAudioQualityReport report = Analyze(Tone(1.0, amplitude: 1000, offset: 500), "Hello world");

        Assert.DoesNotContain(report.Defects, defect => defect.Kind == ChunkAudioDefectKind.DcOffset);
    }

    [Fact]
    public void Native_pop_findings_join_the_quality_score()
    {
        ChunkAudioQualityReport report = Analyze(Tone(2.0), "Hello world again", pops: [0.5, 1.5]);

        Assert.Equal(2, report.DefectCount);
        Assert.All(report.Defects, defect => Assert.Equal(ChunkAudioDefectKind.NativePop, defect.Kind));
        Assert.Equal(0.9, report.MaxSeverity, 9);
        Assert.NotNull(report.SpeakingRateCharsPerSecond);
        Assert.InRange(report.SpeakingRateCharsPerSecond!.Value, 7.4, 7.6);
    }

    private static ChunkAudioQualityReport Analyze(
        short[] samples,
        string text,
        IReadOnlyList<double>? pops = null,
        ChunkLoudnessResult? loudness = null) =>
        ChunkAudioQuality.Analyze(
            samples,
            Rate,
            loudness ?? ChunkLoudness.Measure(samples, Rate),
            text,
            pops);

    private static short[] Tone(
        double seconds,
        double amplitude = 8000,
        double offset = 0,
        double frequencyHz = 1000.0)
    {
        int count = (int)Math.Round(seconds * Rate);
        var samples = new short[count];
        for (int index = 0; index < count; index++)
        {
            samples[index] = (short)Math.Round(
                offset + (amplitude * Math.Sin(2.0 * Math.PI * frequencyHz * index / Rate)));
        }
        return samples;
    }

    private static short[] WithRun(short[] samples, int runLength, short value)
    {
        short[] copy = [.. samples];
        for (int index = 0; index < runLength; index++)
            copy[12000 + index] = value;
        return copy;
    }
}
