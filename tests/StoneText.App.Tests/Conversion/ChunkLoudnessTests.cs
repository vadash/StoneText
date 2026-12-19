using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The per-chunk loudness measurement at the commit seam: active speech RMS and peak in dBFS,
/// the active speech span, the -45 dBFS and mean-relative gates, and the linear leveling gain with
/// its [-12, +12] dB clamp and -1.5 dBFS peak guard.
/// </summary>
public sealed class ChunkLoudnessTests
{
    [Fact]
    public void A_speech_tone_measures_its_rms_peak_and_span_with_silence_gated_out()
    {
        const int rate = 48000;
        short[] speech = Tone(rate, seconds: 1.0, amplitude: 0.25);
        short[] samples = [.. Silence(rate, 2.0), .. speech, .. Silence(rate, 2.0)];

        ChunkLoudnessResult measured = ChunkLoudness.Measure(samples, rate);

        Assert.NotNull(measured.ActiveRmsDbfs);
        Assert.InRange(measured.ActiveRmsDbfs.Value, -15.15, -14.95);
        Assert.NotNull(measured.PeakDbfs);
        Assert.InRange(measured.PeakDbfs.Value, -12.15, -11.95);
        Assert.NotNull(measured.ActiveDurationSeconds);
        Assert.InRange(measured.ActiveDurationSeconds.Value, 0.99, 1.0);
    }

    [Theory]
    [InlineData(0.03, -33.47, -30.46)]
    [InlineData(0.5, -9.03, -6.02)]
    public void Quiet_and_loud_speech_measure_their_own_rms_and_peak(
        double amplitude, double expectedRms, double expectedPeak)
    {
        const int rate = 24000;
        short[] samples = Tone(rate, seconds: 1.0, amplitude: amplitude);

        ChunkLoudnessResult measured = ChunkLoudness.Measure(samples, rate);

        Assert.NotNull(measured.ActiveRmsDbfs);
        Assert.Equal(expectedRms, measured.ActiveRmsDbfs.Value, 1);
        Assert.NotNull(measured.PeakDbfs);
        Assert.Equal(expectedPeak, measured.PeakDbfs.Value, 1);
    }

    [Fact]
    public void Frames_more_than_ten_db_below_the_ungated_mean_are_gated_out()
    {
        const int rate = 24000;
        short[] samples =
        [
            .. Tone(rate, seconds: 1.0, amplitude: 0.5),
            .. Tone(rate, seconds: 1.0, amplitude: 0.03),
        ];

        ChunkLoudnessResult measured = ChunkLoudness.Measure(samples, rate);

        Assert.NotNull(measured.ActiveRmsDbfs);
        Assert.InRange(measured.ActiveRmsDbfs.Value, -9.15, -8.9);
        Assert.NotNull(measured.PeakDbfs);
        Assert.InRange(measured.PeakDbfs.Value, -6.15, -5.9);
    }

    [Fact]
    public void The_active_span_runs_from_the_first_to_the_last_sample_above_minus_42_dbfs_peak()
    {
        const int rate = 8000;
        var samples = new short[8000];
        samples[1000] = 10000;
        samples[1999] = 10000;

        ChunkLoudnessResult measured = ChunkLoudness.Measure(samples, rate);

        Assert.Equal(1000 / 8000.0, measured.ActiveDurationSeconds);
    }

    [Fact]
    public void Pure_silence_measures_null_and_requests_zero_gain()
    {
        ChunkLoudnessResult measured = ChunkLoudness.Measure(Silence(24000, 1.0), 24000);

        Assert.Null(measured.ActiveRmsDbfs);
        Assert.Null(measured.PeakDbfs);
        Assert.Null(measured.ActiveDurationSeconds);
        Assert.Equal(0.0, ChunkLoudness.ComputeGainDb(measured.ActiveRmsDbfs, measured.PeakDbfs));
    }

    [Theory]
    [InlineData(-30.0, -20.0, 10.0)]
    [InlineData(-12.0, -2.0, -8.0)]
    [InlineData(-26.0, -4.0, 2.5)]
    [InlineData(-40.0, -30.0, 12.0)]
    [InlineData(-30.0, null, 10.0)]
    public void Gain_targets_minus_20_dbfs_and_honors_the_clamp_and_peak_guard(
        double activeRmsDbfs, double? peakDbfs, double expectedGain)
    {
        Assert.Equal(expectedGain, ChunkLoudness.ComputeGainDb(activeRmsDbfs, peakDbfs), 5);
    }

    [Fact]
    public void Gain_clamps_at_minus_twelve_db()
    {
        Assert.Equal(-12.0, ChunkLoudness.ComputeGainDb(0.0, -40.0));
    }

    [Fact]
    public void The_peak_guard_keeps_the_peak_at_or_below_minus_one_point_five_dbfs()
    {
        double gain = ChunkLoudness.ComputeGainDb(-26.0, -2.0);

        Assert.Equal(0.5, gain, 5);
        Assert.True(-2.0 + gain <= -1.5);
    }

    [Theory]
    [InlineData(double.NaN, -10.0)]
    [InlineData(double.PositiveInfinity, -10.0)]
    public void Non_finite_active_measurements_request_no_gain(double activeRmsDbfs, double peakDbfs)
    {
        Assert.Equal(0.0, ChunkLoudness.ComputeGainDb(activeRmsDbfs, peakDbfs));
    }

    [Fact]
    public void A_non_finite_peak_is_ignored_by_the_peak_guard()
    {
        Assert.Equal(10.0, ChunkLoudness.ComputeGainDb(-30.0, double.NaN), 5);
    }

    private static short[] Tone(int sampleRateHz, double seconds, double amplitude, double frequencyHz = 1000.0)
    {
        int count = (int)Math.Round(sampleRateHz * seconds);
        var samples = new short[count];
        for (int index = 0; index < count; index++)
        {
            samples[index] = (short)Math.Round(
                amplitude * 32767.0 * Math.Sin(2.0 * Math.PI * frequencyHz * index / sampleRateHz));
        }
        return samples;
    }

    private static short[] Silence(int sampleRateHz, double seconds) =>
        new short[(int)Math.Round(sampleRateHz * seconds)];
}
