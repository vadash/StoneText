namespace StoneText.App.Conversion;

/// <summary>
/// The frozen output policy of the finished audiobook: the container and codec settings the later
/// export slice will use, plus the numeric naming scheme. It is created from configuration before
/// a conversion starts and written into the checkpoint, so later slices never re-read settings.
/// </summary>
public sealed record OutputPolicy(
    string Container,
    string RateControl,
    string Channels,
    int NominalBitrateBps,
    int CompressionLevel,
    string NamingScheme,
    int NamingWidth,
    int ChapterStep)
{
    public const string OpusContainer = "ogg_opus";

    public const string VbrRateControl = "vbr";

    public const string MonoChannels = "mono";

    public const string NumericNamingScheme = "numeric";

    public const int NumericNamingWidth = 6;

    public const int NamingChapterStep = 100;

    public const int MinimumBitrateBps = 500;

    public const int MaximumBitrateBps = 256000;

    public const int MinimumCompressionLevel = 0;

    public const int MaximumCompressionLevel = 10;

    /// <summary>Builds the one v1 output policy from the configured bitrate and compression level.</summary>
    public static OutputPolicy Create(int nominalBitrateBps, int compressionLevel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nominalBitrateBps, MinimumBitrateBps, nameof(nominalBitrateBps));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(nominalBitrateBps, MaximumBitrateBps, nameof(nominalBitrateBps));
        ArgumentOutOfRangeException.ThrowIfLessThan(compressionLevel, MinimumCompressionLevel, nameof(compressionLevel));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(compressionLevel, MaximumCompressionLevel, nameof(compressionLevel));
        return new OutputPolicy(
            OpusContainer,
            VbrRateControl,
            MonoChannels,
            nominalBitrateBps,
            compressionLevel,
            NumericNamingScheme,
            NumericNamingWidth,
            NamingChapterStep);
    }
}
