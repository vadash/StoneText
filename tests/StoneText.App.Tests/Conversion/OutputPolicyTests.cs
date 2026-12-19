using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>The frozen output policy is validated by field name and never defaults.</summary>
public sealed class OutputPolicyTests
{
    [Theory]
    [InlineData(499, 7, "nominalBitrateBps")]
    [InlineData(11999, 7, "nominalBitrateBps")]
    [InlineData(256001, 7, "nominalBitrateBps")]
    [InlineData(48000, -1, "compressionLevel")]
    [InlineData(48000, 11, "compressionLevel")]
    public void Out_of_range_values_are_rejected_by_field_name(
        int bitrate, int compression, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(bitrate, compression, 200, 600));

        Assert.Equal(field, failure.ParamName);
    }

    [Fact]
    public void Minimum_bitrate_boundary_is_twelve_thousand()
    {
        OutputPolicy policy = OutputPolicy.Create(12_000, 7, 200, 600);

        Assert.Equal(12_000, OutputPolicy.MinimumBitrateBps);
        Assert.Equal(12_000, policy.NominalBitrateBps);
    }

    [Fact]
    public void Create_defaults_target_loudness_to_minus_17_lufs()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.Equal(-17.0, policy.TargetLoudnessLufs);
        Assert.Equal(-17.0, OutputPolicy.DefaultTargetLoudnessLufs);
        Assert.Equal(-20.0, OutputPolicy.LegacyTargetLoudnessLufs);
    }

    [Theory]
    [InlineData(-24.1)]
    [InlineData(-11.9)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Out_of_range_target_loudness_is_rejected_by_field_name(double target)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, targetLoudnessLufs: target));

        Assert.Equal("targetLoudnessLufs", failure.ParamName);
    }

    [Theory]
    [InlineData(-24.1)]
    [InlineData(-11.9)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Policy_gate_rejects_out_of_range_target_loudness(double target)
    {
        OutputPolicy valid = OutputPolicy.Create(48000, 7, 200, 600);

        InvalidOutputPolicyException failure = Assert.Throws<InvalidOutputPolicyException>(
            () => OpusExportPolicy.RequireValid(valid with { TargetLoudnessLufs = target }));

        Assert.Contains("target loudness", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not re-encoded", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(48000, 7, -1, 600, "sentenceGapMs")]
    [InlineData(48000, 7, 1001, 600, "sentenceGapMs")]
    [InlineData(48000, 7, 200, -1, "paragraphGapMs")]
    [InlineData(48000, 7, 200, 1001, "paragraphGapMs")]
    public void Out_of_range_gaps_are_rejected_by_field_name(
        int bitrate, int compression, int sentenceGapMs, int paragraphGapMs, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(bitrate, compression, sentenceGapMs, paragraphGapMs));

        Assert.Equal(field, failure.ParamName);
    }

    [Theory]
    [InlineData(-1, "chapterGapMs")]
    [InlineData(10001, "chapterGapMs")]
    public void Out_of_range_chapter_gap_is_rejected_by_field_name(int chapterGapMs, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, chapterGapMs: chapterGapMs));

        Assert.Equal(field, failure.ParamName);
    }

    [Theory]
    [InlineData(-1, "headingGapMs")]
    [InlineData(10001, "headingGapMs")]
    public void Out_of_range_heading_gap_is_rejected_by_field_name(int headingGapMs, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, headingGapMs: headingGapMs));

        Assert.Equal(field, failure.ParamName);
    }

    [Theory]
    [InlineData(-1, "sceneBreakGapMs")]
    [InlineData(10001, "sceneBreakGapMs")]
    public void Out_of_range_scene_break_gap_is_rejected_by_field_name(int sceneBreakGapMs, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, sceneBreakGapMs: sceneBreakGapMs));

        Assert.Equal(field, failure.ParamName);
    }

    [Theory]
    [InlineData(-1, "roleSwitchGapMs")]
    [InlineData(1001, "roleSwitchGapMs")]
    public void Out_of_range_role_switch_gap_is_rejected_by_field_name(int roleSwitchGapMs, string field)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, roleSwitchGapMs: roleSwitchGapMs));

        Assert.Equal(field, failure.ParamName);
    }

    [Fact]
    public void Create_defaults_the_new_conversion_gaps()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7);

        Assert.Equal(280, policy.SentenceGapMs);
        Assert.Equal(650, policy.ParagraphGapMs);
        Assert.Equal(1500, policy.ChapterGapMs);
        Assert.Equal(1200, policy.HeadingGapMs);
        Assert.Equal(2000, policy.SceneBreakGapMs);
        Assert.Equal(180, policy.RoleSwitchGapMs);
    }

    [Fact]
    public void The_identity_appends_the_role_switch_gap_only_when_nonzero()
    {
        OutputPolicy baseline = OutputPolicy.Create(48000, 7, 200, 600);
        string withRole = OpusExportPolicy.Identity(baseline);

        Assert.Contains("-role-180/", withRole, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "-role-",
            OpusExportPolicy.Identity(baseline with { RoleSwitchGapMs = 0 }),
            StringComparison.Ordinal);
        Assert.NotEqual(withRole, OpusExportPolicy.Identity(baseline with { RoleSwitchGapMs = 0 }));
        Assert.NotEqual(withRole, OpusExportPolicy.Identity(baseline with { RoleSwitchGapMs = 220 }));
    }

    [Fact]
    public void The_valid_policy_carries_the_one_v1_shape()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.Equal("ogg_opus", policy.Container);
        Assert.Equal("vbr", policy.RateControl);
        Assert.Equal("mono", policy.Channels);
        Assert.Equal(48000, policy.NominalBitrateBps);
        Assert.Equal(7, policy.CompressionLevel);
        Assert.Equal(200, policy.SentenceGapMs);
        Assert.Equal(600, policy.ParagraphGapMs);
        Assert.Equal(1500, policy.ChapterGapMs);
        Assert.Equal(1200, policy.HeadingGapMs);
        Assert.Equal(2000, policy.SceneBreakGapMs);
        Assert.Equal(180, policy.RoleSwitchGapMs);
        Assert.Equal("numeric", policy.NamingScheme);
        Assert.Equal(6, policy.NamingWidth);
        Assert.Equal(100, policy.ChapterStep);
        Assert.True(policy.PerChunkLevelingEnabled);
        Assert.Equal(-17.0, policy.TargetLoudnessLufs);
    }

    [Fact]
    public void The_identity_changes_when_either_gap_changes()
    {
        OutputPolicy baseline = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.NotEqual(
            OpusExportPolicy.Identity(baseline),
            OpusExportPolicy.Identity(OutputPolicy.Create(48000, 7, 0, 600)));
        Assert.NotEqual(
            OpusExportPolicy.Identity(baseline),
            OpusExportPolicy.Identity(OutputPolicy.Create(48000, 7, 200, 1000)));
    }

    [Fact]
    public void The_identity_changes_when_the_chapter_gap_changes()
    {
        OutputPolicy baseline = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.NotEqual(
            OpusExportPolicy.Identity(baseline),
            OpusExportPolicy.Identity(baseline with { ChapterGapMs = 0 }));
    }

    [Fact]
    public void The_identity_changes_when_the_heading_or_scene_break_gap_changes()
    {
        OutputPolicy baseline = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.NotEqual(
            OpusExportPolicy.Identity(baseline),
            OpusExportPolicy.Identity(baseline with { HeadingGapMs = 0 }));
        Assert.NotEqual(
            OpusExportPolicy.Identity(baseline),
            OpusExportPolicy.Identity(baseline with { SceneBreakGapMs = 0 }));
    }

    [Theory]
    [InlineData(SeamClass.Chapter, 1500)]
    [InlineData(SeamClass.Paragraph, 600)]
    [InlineData(SeamClass.Sentence, 200)]
    [InlineData(SeamClass.Heading, 1200)]
    [InlineData(SeamClass.SceneBreak, 2000)]
    [InlineData(SeamClass.RoleSwitch, 180)]
    [InlineData(SeamClass.None, 0)]
    [InlineData((SeamClass)99, 0)]
    public void Gap_lookup_owns_the_seam_map(SeamClass seam, int expected)
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.Equal(expected, policy.GapAfterMs(seam));
    }

    [Fact]
    public void Create_defaults_all_six_chain_effects_to_on()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.True(policy.EqualizerEnabled);
        Assert.True(policy.DeEsserEnabled);
        Assert.True(policy.CompressorEnabled);
        Assert.True(policy.SilenceRemovalEnabled);
        Assert.True(policy.NormalizeEnabled);
        Assert.True(policy.FadeInEnabled);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void The_identity_changes_when_any_chain_toggle_flips(int effect)
    {
        OutputPolicy baseline = OutputPolicy.Create(48000, 7, 200, 600);
        OutputPolicy flipped = Flip(baseline, effect);

        Assert.NotEqual(OpusExportPolicy.Identity(baseline), OpusExportPolicy.Identity(flipped));
    }

    private static OutputPolicy Flip(OutputPolicy baseline, int effect) => effect switch
    {
        0 => baseline with { EqualizerEnabled = false },
        1 => baseline with { DeEsserEnabled = false },
        2 => baseline with { CompressorEnabled = false },
        3 => baseline with { SilenceRemovalEnabled = false },
        4 => baseline with { NormalizeEnabled = false },
        _ => baseline with { FadeInEnabled = false },
    };

    [Fact]
    public void Chain_off_identity_equals_today_identity()
    {
        OutputPolicy policy = OutputPolicy.Create(
            48000, 7, 200, 600, false, false, false, false, false, false,
            headingGapMs: 0, sceneBreakGapMs: 0, perChunkLevelingEnabled: false);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-1500-role-180/numeric-6-100/lufs--17",
            OpusExportPolicy.Identity(policy));
    }

    [Fact]
    public void Per_chunk_leveling_changes_the_identity_and_is_on_by_default()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.True(policy.PerChunkLevelingEnabled);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-1500-heading-1200-scene-2000-role-180/numeric-6-100/chain-111111/level-chunk/lufs--17",
            OpusExportPolicy.Identity(policy));
        Assert.NotEqual(
            OpusExportPolicy.Identity(policy),
            OpusExportPolicy.Identity(policy with { PerChunkLevelingEnabled = false }));
    }

    [Fact]
    public void Target_loudness_appends_identity_suffix_only_when_not_legacy()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.EndsWith("/lufs--17", OpusExportPolicy.Identity(policy), StringComparison.Ordinal);
        OutputPolicy legacy = policy with { TargetLoudnessLufs = OutputPolicy.LegacyTargetLoudnessLufs };
        Assert.DoesNotContain("/lufs-", OpusExportPolicy.Identity(legacy), StringComparison.Ordinal);
        Assert.NotEqual(OpusExportPolicy.Identity(policy), OpusExportPolicy.Identity(legacy));
        Assert.NotEqual(
            OpusExportPolicy.Identity(policy),
            OpusExportPolicy.Identity(policy with { TargetLoudnessLufs = -16.0 }));
    }

    [Fact]
    public void Policy_frozen_before_target_loudness_loads_legacy_minus_20_and_keeps_historical_identity()
    {
        const string beforeTarget =
            """{"container":"ogg_opus","rate_control":"vbr","channels":"mono","nominal_bitrate_bps":48000,"compression_level":7,"sentence_gap_ms":200,"paragraph_gap_ms":600,"naming_scheme":"numeric","naming_width":6,"chapter_step":100,"equalizer_enabled":true,"de_esser_enabled":true,"compressor_enabled":true,"silence_removal_enabled":true,"normalize_enabled":true,"fade_in_enabled":true,"chapter_gap_ms":5000,"heading_gap_ms":1200,"scene_break_gap_ms":2000}""";

        OutputPolicy? frozen = System.Text.Json.JsonSerializer.Deserialize<OutputPolicy>(
            beforeTarget, ConversionJson.Options);
        Assert.NotNull(frozen);

        Assert.Equal(-20.0, frozen.TargetLoudnessLufs);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-5000-heading-1200-scene-2000/numeric-6-100/chain-111111",
            OpusExportPolicy.Identity(frozen));
    }

    [Fact]
    public void Policy_frozen_before_the_heading_and_scene_gaps_loads_them_zero_and_keeps_today_identity()
    {
        const string beforeHeadingAndScene = """{"container":"ogg_opus","rate_control":"vbr","channels":"mono","nominal_bitrate_bps":48000,"compression_level":7,"sentence_gap_ms":200,"paragraph_gap_ms":600,"naming_scheme":"numeric","naming_width":6,"chapter_step":100,"chapter_gap_ms":5000}""";

        OutputPolicy? frozen = System.Text.Json.JsonSerializer.Deserialize<OutputPolicy>(
            beforeHeadingAndScene, ConversionJson.Options);
        Assert.NotNull(frozen);

        Assert.Equal(0, frozen.HeadingGapMs);
        Assert.Equal(0, frozen.SceneBreakGapMs);
        Assert.Equal(0, frozen.RoleSwitchGapMs);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-5000/numeric-6-100",
            OpusExportPolicy.Identity(frozen));
    }

    [Fact]
    public void Policy_frozen_before_the_chain_loads_chain_off_and_keeps_today_identity()
    {
        const string beforeChain = """{"container":"ogg_opus","rate_control":"vbr","channels":"mono","nominal_bitrate_bps":48000,"compression_level":7,"sentence_gap_ms":200,"paragraph_gap_ms":600,"naming_scheme":"numeric","naming_width":6,"chapter_step":100}""";

        OutputPolicy? frozen = System.Text.Json.JsonSerializer.Deserialize<OutputPolicy>(
            beforeChain, ConversionJson.Options);
        Assert.NotNull(frozen);

        Assert.False(frozen.EqualizerEnabled);
        Assert.False(frozen.DeEsserEnabled);
        Assert.False(frozen.CompressorEnabled);
        Assert.False(frozen.SilenceRemovalEnabled);
        Assert.False(frozen.NormalizeEnabled);
        Assert.False(frozen.FadeInEnabled);
        Assert.False(frozen.PerChunkLevelingEnabled);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600/numeric-6-100",
            OpusExportPolicy.Identity(frozen));
    }

    [Fact]
    public void Policy_frozen_before_per_chunk_leveling_loads_it_off_and_keeps_historical_identity()
    {
        const string beforeLeveling = """{"container":"ogg_opus","rate_control":"vbr","channels":"mono","nominal_bitrate_bps":48000,"compression_level":7,"sentence_gap_ms":200,"paragraph_gap_ms":600,"naming_scheme":"numeric","naming_width":6,"chapter_step":100,"equalizer_enabled":true,"de_esser_enabled":true,"compressor_enabled":true,"silence_removal_enabled":true,"normalize_enabled":true,"fade_in_enabled":true,"chapter_gap_ms":5000,"heading_gap_ms":1200,"scene_break_gap_ms":2000}""";

        OutputPolicy? frozen = System.Text.Json.JsonSerializer.Deserialize<OutputPolicy>(
            beforeLeveling, ConversionJson.Options);
        Assert.NotNull(frozen);

        Assert.False(frozen.PerChunkLevelingEnabled);
        Assert.Equal(0, frozen.RoleSwitchGapMs);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-5000-heading-1200-scene-2000/numeric-6-100/chain-111111",
            OpusExportPolicy.Identity(frozen));
    }

    [Fact]
    public void Policy_frozen_with_a_role_switch_gap_keeps_it_in_the_identity()
    {
        const string withRole = """{"container":"ogg_opus","rate_control":"vbr","channels":"mono","nominal_bitrate_bps":48000,"compression_level":7,"sentence_gap_ms":200,"paragraph_gap_ms":600,"naming_scheme":"numeric","naming_width":6,"chapter_step":100,"chapter_gap_ms":5000,"heading_gap_ms":1200,"scene_break_gap_ms":2000,"role_switch_gap_ms":180}""";

        OutputPolicy? frozen = System.Text.Json.JsonSerializer.Deserialize<OutputPolicy>(
            withRole, ConversionJson.Options);
        Assert.NotNull(frozen);

        Assert.Equal(180, frozen.RoleSwitchGapMs);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-5000-heading-1200-scene-2000-role-180/numeric-6-100",
            OpusExportPolicy.Identity(frozen));
    }

    [Fact]
    public void Target_loudness_identity_preserves_three_decimal_precision()
    {
        OutputPolicy defaultTarget = OutputPolicy.Create(48000, 7, 280, 650, targetLoudnessLufs: -17.0);
        OutputPolicy fineTarget = OutputPolicy.Create(48000, 7, 280, 650, targetLoudnessLufs: -17.04);

        Assert.NotEqual(
            OpusExportPolicy.Identity(defaultTarget),
            OpusExportPolicy.Identity(fineTarget));
    }

    [Fact]
    public void Create_defaults_to_the_ogg_opus_container()
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.Equal(OutputPolicy.OpusContainer, policy.Container);
        Assert.Equal(OutputPolicy.VbrRateControl, policy.RateControl);
        Assert.False(policy.IsM4bAac);
    }

    [Fact]
    public void M4b_container_uses_its_rate_control_and_a_distinct_identity()
    {
        OutputPolicy opus = OutputPolicy.Create(48000, 7, 200, 600);
        OutputPolicy m4b = OutputPolicy.Create(48000, 7, 200, 600, container: OutputPolicy.M4bContainer);

        Assert.Equal(OutputPolicy.M4bContainer, m4b.Container);
        Assert.Equal(OutputPolicy.CbrRateControl, m4b.RateControl);
        Assert.True(m4b.IsM4bAac);
        Assert.Contains("m4b_aac/cbr/mono/48000bps", OpusExportPolicy.Identity(m4b), StringComparison.Ordinal);
        Assert.NotEqual(OpusExportPolicy.Identity(opus), OpusExportPolicy.Identity(m4b));
        OpusExportPolicy.RequireValid(m4b);
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("ogg")]
    [InlineData("")]
    public void Create_rejects_an_unknown_container_by_field_name(string container)
    {
        ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(
            () => OutputPolicy.Create(48000, 7, 200, 600, container: container));

        Assert.Equal("container", failure.ParamName);
    }

    [Fact]
    public void Policy_gate_rejects_an_unknown_container_and_a_mismatched_rate_control()
    {
        OutputPolicy valid = OutputPolicy.Create(48000, 7, 200, 600);

        InvalidOutputPolicyException containerFailure = Assert.Throws<InvalidOutputPolicyException>(
            () => OpusExportPolicy.RequireValid(valid with { Container = "mp3" }));
        Assert.Contains("container", containerFailure.Message, StringComparison.OrdinalIgnoreCase);

        OutputPolicy m4b = OutputPolicy.Create(48000, 7, 200, 600, container: OutputPolicy.M4bContainer);
        InvalidOutputPolicyException rateFailure = Assert.Throws<InvalidOutputPolicyException>(
            () => OpusExportPolicy.RequireValid(m4b with { RateControl = OutputPolicy.VbrRateControl }));
        Assert.Contains("rate control", rateFailure.Message, StringComparison.OrdinalIgnoreCase);
    }
}
