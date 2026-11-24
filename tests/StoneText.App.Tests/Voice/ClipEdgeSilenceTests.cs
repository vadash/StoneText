using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The pure edge-silence rewrite on synthetic buffers: detect at the -40 dBFS peak, trim or
/// zero-pad both edges to exactly 300 ms, copy the interior verbatim, and fade only a padding
/// junction that meets a sample above the threshold.
/// </summary>
public sealed class ClipEdgeSilenceTests
{
    private const int Rate = 1000;
    private const int Target = 300;
    private const short Speech = 12000;

    [Fact]
    public void Trims_over_long_edges_to_exact_300ms()
    {
        short[] input = [.. Repeat(0, 900), .. Repeat(Speech, 600), .. Repeat(0, 700)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.False(result.Skipped);
        Assert.False(result.Faded);
        Assert.Equal(1200, result.Samples.Length);
        Assert.All(result.Samples[..Target], sample => Assert.Equal((short)0, sample));
        Assert.All(result.Samples[Target..(Target + 600)], sample => Assert.Equal(Speech, sample));
        Assert.All(result.Samples[(Target + 600)..], sample => Assert.Equal((short)0, sample));
    }

    [Fact]
    public void Pads_short_edges_to_exact_300ms()
    {
        short[] input = [.. Repeat(0, 100), .. Repeat(Speech, 900), .. Repeat(0, 50)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.False(result.Skipped);
        Assert.Equal(1500, result.Samples.Length);
        Assert.All(result.Samples[..Target], sample => Assert.Equal((short)0, sample));
        Assert.All(result.Samples[Target..(Target + 900)], sample => Assert.Equal(Speech, sample));
        Assert.All(result.Samples[(Target + 900)..], sample => Assert.Equal((short)0, sample));
    }

    [Fact]
    public void Skips_edges_already_within_the_fade_slack()
    {
        short[] input =
        [
            .. Repeat(0, Target + 64),
            .. Repeat(Speech, 600),
            .. Repeat(0, Target + 64),
        ];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.True(result.Skipped);
        Assert.False(result.Faded);
        Assert.Same(input, result.Samples);
    }

    [Fact]
    public void Skips_an_all_quiet_file()
    {
        short[] input = Repeat(0, 2000);

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.True(result.Skipped);
        Assert.Same(input, result.Samples);
    }

    [Fact]
    public void Skips_when_the_trimmed_core_would_fall_under_half_a_second()
    {
        short[] input = Repeat(Speech, 400);

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.True(result.Skipped);
        Assert.Same(input, result.Samples);
    }

    [Fact]
    public void Applies_a_128_sample_fade_where_the_leading_pad_meets_speech()
    {
        short[] input = [.. Repeat(Speech, 600), .. Repeat(0, 100)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.True(result.Faded);
        Assert.Equal(1200, result.Samples.Length);
        short[] fade = result.Samples[Target..(Target + ClipEdgeSilence.FadeSamples)];
        Assert.Equal((short)0, fade[0]);
        Assert.True(fade[^1] < Speech);
        Assert.Equal(Speech, result.Samples[Target + ClipEdgeSilence.FadeSamples]);
        Assert.All(fade, sample => Assert.InRange(sample, (short)0, Speech));
        for (int index = 1; index < fade.Length; index++)
        {
            Assert.True(fade[index] >= fade[index - 1]);
            Assert.True(fade[index] - fade[index - 1] <= Speech / 128 + 1);
        }
        Assert.All(result.Samples[900..], sample => Assert.Equal((short)0, sample));
    }

    [Fact]
    public void Applies_a_128_sample_fade_where_the_trailing_pad_meets_speech()
    {
        short[] input = [.. Repeat(0, 100), .. Repeat(Speech, 700)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.True(result.Faded);
        Assert.Equal(1300, result.Samples.Length);
        Assert.All(result.Samples[..200], sample => Assert.Equal((short)0, sample));
        int fadeStart = result.Samples.Length - Target - ClipEdgeSilence.FadeSamples;
        short[] fade = result.Samples[fadeStart..(fadeStart + ClipEdgeSilence.FadeSamples)];
        Assert.Equal(Speech, result.Samples[fadeStart - 1]);
        Assert.True(fade[0] < Speech);
        Assert.Equal((short)0, fade[^1]);
        Assert.Equal((short)0, result.Samples[fadeStart + ClipEdgeSilence.FadeSamples]);
        Assert.All(fade, sample => Assert.InRange(sample, (short)0, Speech));
        for (int index = 1; index < fade.Length; index++)
        {
            Assert.True(fade[index] <= fade[index - 1]);
            Assert.True(fade[index - 1] - fade[index] <= Speech / 128 + 1);
        }
        Assert.All(result.Samples[1000..], sample => Assert.Equal((short)0, sample));
    }

    [Fact]
    public void Leaves_the_junction_verbatim_when_a_pad_meets_a_quiet_sample()
    {
        short[] input = [.. Repeat(100, 100), .. Repeat(Speech, 800), .. Repeat(100, 100)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.False(result.Skipped);
        Assert.False(result.Faded);
        Assert.Equal(1400, result.Samples.Length);
        Assert.Equal((short)100, result.Samples[200]);
        Assert.Equal((short)100, result.Samples[201]);
        Assert.All(result.Samples[1100..1200], sample => Assert.Equal((short)100, sample));
    }

    [Fact]
    public void Copies_the_interior_samples_verbatim()
    {
        short[] core = new short[600];
        for (int index = 0; index < core.Length; index++)
            core[index] = (short)(400 + index);
        short[] input = [.. Repeat(0, 500), .. core, .. Repeat(0, 500)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, Rate);

        Assert.Equal(1200, result.Samples.Length);
        Assert.Equal(core, result.Samples[300..900]);
    }

    [Fact]
    public void Treats_327_as_quiet_and_328_as_speech()
    {
        short[] quietCore = Repeat(327, 600);
        short[] quietInput = [.. Repeat(0, 500), .. quietCore, .. Repeat(0, 500)];
        ClipEdgeSilenceResult quietResult = ClipEdgeSilence.Normalize(quietInput, Rate);

        short[] speechCore = Repeat(328, 600);
        short[] speechInput = [.. Repeat(0, 500), .. speechCore, .. Repeat(0, 500)];
        ClipEdgeSilenceResult speechResult = ClipEdgeSilence.Normalize(speechInput, Rate);

        Assert.True(quietResult.Skipped);
        Assert.Same(quietInput, quietResult.Samples);
        Assert.False(speechResult.Skipped);
        Assert.Equal((short)328, speechResult.Samples[300]);
        Assert.Equal((short)328, speechResult.Samples[899]);
    }

    [Fact]
    public void Worked_example_trims_the_lead_and_pads_the_trail_to_the_same_length()
    {
        short[] input = [.. Repeat(0, 12000), .. Repeat(Speech, 9000), .. Repeat(0, 2400)];

        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(input, 24000);

        Assert.Equal(23400, result.Samples.Length);
        Assert.All(result.Samples[..7200], sample => Assert.Equal((short)0, sample));
        Assert.All(result.Samples[7200..16200], sample => Assert.Equal(Speech, sample));
        Assert.All(result.Samples[16200..], sample => Assert.Equal((short)0, sample));
    }

    private static short[] Repeat(short value, int count)
    {
        var samples = new short[count];
        Array.Fill(samples, value);
        return samples;
    }
}
