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

    [Fact]
    public void A_pop_at_either_buffer_edge_reports_its_exact_time()
    {
        short[] pcm = new short[Rate];
        pcm[0] = 30000;
        pcm[^1] = 30000;

        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, Rate);

        Assert.Equal(2, hits.Count);
        Assert.Equal(0.0, hits[0], 6);
        Assert.Equal((Rate - 1) / (double)Rate, hits[1], 6);
    }

    [Fact]
    public void Hits_exactly_the_merge_span_apart_report_separately_but_one_sample_closer_merge()
    {
        int merge = (int)Math.Round(NativePopDetector.MergeSeconds * Rate);
        short[] separate = new short[Rate * 2];
        separate[1000] = 30000;
        separate[1000 + merge] = 30000;

        IReadOnlyList<double> separateHits = NativePopDetector.Scan(separate, Rate);

        Assert.Equal(2, separateHits.Count);
        Assert.Equal(1000 / (double)Rate, separateHits[0], 6);
        Assert.Equal((1000 + merge) / (double)Rate, separateHits[1], 6);

        short[] merged = new short[Rate * 2];
        merged[1000] = 30000;
        merged[1000 + merge - 1] = 30000;

        IReadOnlyList<double> mergedHits = NativePopDetector.Scan(merged, Rate);

        Assert.Equal(1000 / (double)Rate, Assert.Single(mergedHits), 6);
    }

    [Fact]
    public void Scanning_many_candidates_allocates_constant_extra_memory()
    {
        short[] pcm = new short[400_000];
        const int spacing = 12_500;
        var expected = new double[32];
        for (int index = 0; index < expected.Length; index++)
        {
            int at = 5_000 + (index * spacing);
            pcm[at] = 30000;
            expected[index] = at / (double)Rate;
        }

        _ = NativePopDetector.Scan([30000], Rate);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<double> hits = NativePopDetector.Scan(pcm, Rate);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 512 * 1024, $"Scanning allocated {allocated} bytes.");
        Assert.Equal(expected.Length, hits.Count);
        for (int index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index], hits[index], 6);
    }

    private static short[] Silence(int seconds) => new short[Rate * seconds];
}
