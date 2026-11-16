using System.Globalization;
using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

public sealed class AudioChainFilterTests
{
    [Fact]
    public void Empty_when_all_effects_off()
    {
        Assert.Equal(string.Empty, AudioChainFilter.Build(AllOff(), 0.2));
    }

    [Fact]
    public void Silence_only_clamps_stop_silence_to_the_part_gap_floor()
    {
        Assert.Contains("stop_silence=0.3", AudioChainFilter.Build(SilenceOnly(), 0.1), StringComparison.Ordinal);
        Assert.Contains("stop_silence=0.5", AudioChainFilter.Build(SilenceOnly(), 0.5), StringComparison.Ordinal);
    }

    [Fact]
    public void Silence_removal_trims_only_the_leading_period()
    {
        // A nonzero stop side deletes every silence period longer than the trailing keep
        // anywhere in the stream, not just the trailing one, so it would eat deliberate seam
        // gaps; the stop side stays off while the start side keeps the leading trim.
        string chain = AudioChainFilter.Build(SilenceOnly(), 0.5);

        Assert.Contains("start_periods=1", chain, StringComparison.Ordinal);
        Assert.Contains("stop_periods=0", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("stop_periods=-1", chain, StringComparison.Ordinal);
    }

    [Fact]
    public void Effect_order_is_eq_deess_compress_silence_normalize_fade()
    {
        string chain = AudioChainFilter.Build(AllOn(), 0.2);

        Assert.True(OrderInChain(chain));
    }

    private static OutputPolicy AllOff() => new(
        OutputPolicy.OpusContainer,
        OutputPolicy.VbrRateControl,
        OutputPolicy.MonoChannels,
        48000,
        7,
        200,
        600,
        OutputPolicy.NumericNamingScheme,
        OutputPolicy.NumericNamingWidth,
        OutputPolicy.NamingChapterStep,
        false,
        false,
        false,
        false,
        false,
        false);

    private static OutputPolicy AllOn() => AllOff() with
    {
        EqualizerEnabled = true,
        DeEsserEnabled = true,
        CompressorEnabled = true,
        SilenceRemovalEnabled = true,
        NormalizeEnabled = true,
        FadeInEnabled = true,
    };

    private static OutputPolicy SilenceOnly() => AllOff() with { SilenceRemovalEnabled = true };

    private static bool OrderInChain(string chain)
    {
        int equalizer = chain.IndexOf("highpass", StringComparison.Ordinal);
        int deesser = chain.IndexOf("deesser", StringComparison.Ordinal);
        int compressor = chain.IndexOf("acompressor", StringComparison.Ordinal);
        int silence = chain.IndexOf("silenceremove", StringComparison.Ordinal);
        int normalize = chain.IndexOf("loudnorm", StringComparison.Ordinal);
        int fade = chain.IndexOf("afade", StringComparison.Ordinal);
        return equalizer >= 0
            && deesser > equalizer
            && compressor > deesser
            && silence > compressor
            && normalize > silence
            && fade > normalize;
    }
}
