using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

public sealed class AudioChainFilterTests
{
    [Fact]
    public void Empty_when_all_effects_off()
    {
        Assert.Equal(string.Empty, AudioChainFilter.Build(AllOff()));
    }

    [Fact]
    public void Silence_removal_is_not_a_part_level_chain_stage()
    {
        Assert.Equal(string.Empty, AudioChainFilter.Build(SilenceOnly()));
        string chain = AudioChainFilter.Build(AllOn());
        Assert.DoesNotContain("silenceremove", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("stop_periods", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("stop_silence", chain, StringComparison.Ordinal);
    }

    [Fact]
    public void Effect_order_is_eq_deess_compress_normalize_fade()
    {
        string chain = AudioChainFilter.Build(AllOn());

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
        int normalize = chain.IndexOf("loudnorm", StringComparison.Ordinal);
        int fade = chain.IndexOf("afade", StringComparison.Ordinal);
        return equalizer >= 0
            && deesser > equalizer
            && compressor > deesser
            && normalize > compressor
            && fade > normalize;
    }
}
