using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>The frozen output policy is validated by field name and never defaults.</summary>
public sealed class OutputPolicyTests
{
    [Theory]
    [InlineData(499, 7, "nominalBitrateBps")]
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
        Assert.Equal("numeric", policy.NamingScheme);
        Assert.Equal(6, policy.NamingWidth);
        Assert.Equal(100, policy.ChapterStep);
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

    [Theory]
    [InlineData(SeamClass.Paragraph, 600)]
    [InlineData(SeamClass.Sentence, 200)]
    [InlineData(SeamClass.None, 0)]
    [InlineData((SeamClass)99, 0)]
    public void Gap_lookup_owns_the_seam_map(SeamClass seam, int expected)
    {
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);

        Assert.Equal(expected, policy.GapAfterMs(seam));
    }
}
