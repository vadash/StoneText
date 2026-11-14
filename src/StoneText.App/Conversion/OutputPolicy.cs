namespace StoneText.App.Conversion;

/// <summary>
/// The frozen output policy of the finished audiobook: the container and codec settings the later
/// export slice uses, the sentence, paragraph, and chapter gaps between speech chunks, the six
/// audio chain toggles in fixed effect order, plus the numeric naming scheme. It is created from
/// configuration before a conversion starts and written into the checkpoint, so later slices never
/// re-read settings. The toggles default to off in this record shape, so a checkpoint written
/// before the chain existed resumes chain-off with today's identity; Create defaults them to on
/// for new conversions. A checkpoint written before the chapter gap existed loads it as zero,
/// so a resumed conversion keeps its recorded silence; Create defaults it to the chapter pause
/// for new conversions.
/// </summary>
public sealed record OutputPolicy(
    string Container,
    string RateControl,
    string Channels,
    int NominalBitrateBps,
    int CompressionLevel,
    int SentenceGapMs,
    int ParagraphGapMs,
    string NamingScheme,
    int NamingWidth,
    int ChapterStep,
    bool EqualizerEnabled = false,
    bool DeEsserEnabled = false,
    bool CompressorEnabled = false,
    bool SilenceRemovalEnabled = false,
    bool NormalizeEnabled = false,
    bool FadeInEnabled = false,
    int ChapterGapMs = 0)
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

    public const int MinimumGapMs = 0;

    public const int MaximumGapMs = 1000;

    public const int MaximumChapterGapMs = 10000;

    public const int DefaultChapterGapMs = 5000;

    /// <summary>Builds the one v1 output policy from the configured encode, gap, and chain values.</summary>
    public static OutputPolicy Create(
        int nominalBitrateBps,
        int compressionLevel,
        int sentenceGapMs,
        int paragraphGapMs,
        bool equalizerEnabled = true,
        bool deEsserEnabled = true,
        bool compressorEnabled = true,
        bool silenceRemovalEnabled = true,
        bool normalizeEnabled = true,
        bool fadeInEnabled = true,
        int chapterGapMs = DefaultChapterGapMs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nominalBitrateBps, MinimumBitrateBps, nameof(nominalBitrateBps));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(nominalBitrateBps, MaximumBitrateBps, nameof(nominalBitrateBps));
        ArgumentOutOfRangeException.ThrowIfLessThan(compressionLevel, MinimumCompressionLevel, nameof(compressionLevel));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(compressionLevel, MaximumCompressionLevel, nameof(compressionLevel));
        ArgumentOutOfRangeException.ThrowIfLessThan(sentenceGapMs, MinimumGapMs, nameof(sentenceGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sentenceGapMs, MaximumGapMs, nameof(sentenceGapMs));
        ArgumentOutOfRangeException.ThrowIfLessThan(paragraphGapMs, MinimumGapMs, nameof(paragraphGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(paragraphGapMs, MaximumGapMs, nameof(paragraphGapMs));
        ArgumentOutOfRangeException.ThrowIfLessThan(chapterGapMs, MinimumGapMs, nameof(chapterGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chapterGapMs, MaximumChapterGapMs, nameof(chapterGapMs));
        return new OutputPolicy(
            OpusContainer,
            VbrRateControl,
            MonoChannels,
            nominalBitrateBps,
            compressionLevel,
            sentenceGapMs,
            paragraphGapMs,
            NumericNamingScheme,
            NumericNamingWidth,
            NamingChapterStep,
            equalizerEnabled,
            deEsserEnabled,
            compressorEnabled,
            silenceRemovalEnabled,
            normalizeEnabled,
            fadeInEnabled,
            chapterGapMs);
    }

    /// <summary>The silence after a chunk with this seam: the chapter gap after a chapter's last chunk, the paragraph gap after a paragraph break, the sentence gap after a sentence end, and no gap after anything else.</summary>
    public int GapAfterMs(SeamClass seam) => seam switch
    {
        SeamClass.Chapter => ChapterGapMs,
        SeamClass.Paragraph => ParagraphGapMs,
        SeamClass.Sentence => SentenceGapMs,
        _ => 0,
    };
}
