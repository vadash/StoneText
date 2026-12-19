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

    [Fact]
    public void Eq_compressor_and_fade_in_use_the_tuned_stage_settings()
    {
        string chain = AudioChainFilter.Build(AllOn());

        Assert.DoesNotContain("lowpass", chain, StringComparison.Ordinal);
        Assert.Contains("highpass=f=80", chain, StringComparison.Ordinal);
        Assert.Contains("equalizer=f=6000:t=q:w=2.5:g=-1.5", chain, StringComparison.Ordinal);
        Assert.Contains("deesser=i=0.25:m=0.4:f=0.5:s=0.4", chain, StringComparison.Ordinal);
        Assert.Contains(
            "acompressor=threshold=-18dB:ratio=2.2:attack=10:release=180:makeup=2dB",
            chain,
            StringComparison.Ordinal);
        Assert.Contains("afade=t=in:ss=0:d=0.015", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("afade=t=in:ss=0:d=0.1", chain, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_policy_builds_single_pass_loudnorm_at_minus_17_lufs()
    {
        string chain = AudioChainFilter.Build(OutputPolicy.Create(48000, 7, 200, 600));

        Assert.Contains("loudnorm=I=-17:LRA=7:TP=-1.0", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("linear=true", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("print_format=json", chain, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_pass_stages_compose_before_normalize_linear_loudnorm_and_after_normalize()
    {
        var measurement = new LoudnormMeasurement(
            InputIntegrated: -20.5,
            InputTruePeak: -2.0,
            InputRange: 8.0,
            InputThreshold: -34.2,
            TargetOffset: 0.5);

        string before = AudioChainFilter.BuildBeforeNormalize(AllOn());
        string linear = AudioChainFilter.LoudnormLinearFilter(-17, measurement);
        string after = AudioChainFilter.BuildAfterNormalize(AllOn());

        Assert.Equal(
            "highpass=f=80,equalizer=f=6000:t=q:w=2.5:g=-1.5,deesser=i=0.25:m=0.4:f=0.5:s=0.4,"
                + "acompressor=threshold=-18dB:ratio=2.2:attack=10:release=180:makeup=2dB",
            before);
        Assert.Equal(
            "loudnorm=I=-17:LRA=7:TP=-1.0:measured_I=-20.5:measured_TP=-2:measured_LRA=8:measured_thresh=-34.2:offset=0.5:linear=true",
            linear);
        Assert.Equal("afade=t=in:ss=0:d=0.015", after);
        Assert.True(OrderInChain($"{before},{linear},{after}"));
    }

    [Fact]
    public void Before_and_after_normalize_are_empty_when_their_toggles_are_off()
    {
        Assert.Equal(string.Empty, AudioChainFilter.BuildBeforeNormalize(AllOff()));
        Assert.Equal(string.Empty, AudioChainFilter.BuildAfterNormalize(AllOff()));
    }

    [Fact]
    public void Loudnorm_measurement_parses_ffmpeg_json_output()
    {
        const string stderr =
            """
            [Parsed_loudnorm_0 @ 00000201535111c0]
            {
              "input_i" : "-20.50",
              "input_tp" : "-2.00",
              "input_lra" : "8.00",
              "input_thresh" : "-34.20",
              "target_offset" : "0.50"
            }
            """;

        LoudnormMeasurement? measurement = LoudnormMeasurement.TryParse(stderr);

        Assert.NotNull(measurement);
        Assert.Equal(-20.5, measurement.InputIntegrated);
        Assert.Equal(-2.0, measurement.InputTruePeak);
        Assert.Equal(8.0, measurement.InputRange);
        Assert.Equal(-34.2, measurement.InputThreshold);
        Assert.Equal(0.5, measurement.TargetOffset);
    }

    [Theory]
    [InlineData("\"input_i\" : \"-inf\", \"input_tp\" : \"-inf\", \"input_lra\" : \"0.00\", \"input_thresh\" : \"-inf\", \"target_offset\" : \"0.00\"")]
    [InlineData("\"input_i\" : \"-20.50\", \"input_tp\" : \"-2.00\", \"input_lra\" : \"8.00\"")]
    [InlineData("FFmpeg printed no loudnorm summary")]
    public void Loudnorm_measurement_returns_null_for_non_finite_or_missing_json(string body)
    {
        string stderr = body.Contains('"') ? "{\n" + body + "\n}" : body;

        Assert.Null(LoudnormMeasurement.TryParse(stderr));
    }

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
