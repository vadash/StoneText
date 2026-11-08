using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The native pop detector on synthetic buffers: an isolated full-scale transient is a pop, loud
/// speech and silence are not, and a burst of hits reports once. The windows are seconds, so the
/// same shape detects at any sample rate.
/// </summary>
public sealed class NativePopDetectorTests
{
    private const int Rate = 24000;

    [Fact]
    public void An_isolated_full_scale_transient_is_a_pop()
    {
        short[] pcm = Silence(1);
        pcm[Rate / 2] = 30000;

        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, Rate);

        Assert.Single(hits);
        Assert.Equal(0.5, hits[0], 6);
    }

    [Fact]
    public void A_plosive_inside_loud_speech_is_not_a_pop()
    {
        short[] pcm = new short[Rate];
        for (int index = 0; index < pcm.Length; index++)
            pcm[index] = (short)(index % 2 == 0 ? 8000 : -8000);
        pcm[Rate / 4] = 32000;

        Assert.Empty(NativePopDetector.Scan(pcm, Rate));
    }

    [Fact]
    public void Quiet_speech_carrying_a_full_scale_sample_is_not_a_pop_either()
    {
        // A syllable this quiet stays under the loud threshold, so the two full-scale samples sit
        // too far apart to look like one transient: neither window concentrates them in its core.
        short[] pcm = new short[Rate];
        for (int index = 0; index < pcm.Length; index++)
            pcm[index] = (short)(index % 2 == 0 ? 900 : -900);
        pcm[Rate / 2] = 30000;
        pcm[(Rate / 2) + 1500] = 20000;

        Assert.Empty(NativePopDetector.Scan(pcm, Rate));
    }

    [Fact]
    public void Silence_has_no_pop()
    {
        Assert.Empty(NativePopDetector.Scan(Silence(1), Rate));
    }

    [Fact]
    public void Hits_closer_than_half_a_second_report_once()
    {
        short[] pcm = Silence(2);
        pcm[Rate / 2] = 30000;
        pcm[(Rate / 2) + (Rate / 5)] = 30000;

        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, Rate);

        Assert.Single(hits);
        Assert.Equal(0.5, hits[0], 6);
    }

    [Fact]
    public void Hits_half_a_second_apart_report_separately()
    {
        short[] pcm = Silence(3);
        pcm[Rate / 2] = 30000;
        pcm[(Rate / 2) + Rate + (Rate / 10)] = 30000;

        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, Rate);

        Assert.Equal(2, hits.Count);
        Assert.Equal(0.5, hits[0], 6);
        Assert.Equal(1.6, hits[1], 6);
    }

    [Fact]
    public void The_windows_follow_the_sample_rate()
    {
        short[] pcm = new short[48000];
        pcm[24000] = 30000;

        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, 48000);

        Assert.Single(hits);
        Assert.Equal(0.5, hits[0], 6);
    }

    private static short[] Silence(int seconds) => new short[Rate * seconds];
}
