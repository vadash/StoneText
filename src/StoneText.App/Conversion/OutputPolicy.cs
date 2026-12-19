namespace StoneText.App.Conversion;

/// <summary>
/// The frozen output policy of the finished audiobook: the container and codec settings the later
/// export slice uses, the sentence, paragraph, chapter, heading, scene-break, and role-switch gaps
/// between speech chunks, the six audio chain toggles in fixed effect order, plus the numeric
/// naming scheme. It is created from configuration before a conversion starts and written into the
/// checkpoint, so later slices never re-read settings. The toggles default to off in this record
/// shape, so a checkpoint written before the chain existed resumes chain-off with today's
/// identity; Create defaults them to on for new conversions. The chapter, heading, scene-break,
/// and role-switch gaps default to zero in this record shape, so checkpoints written before each
/// gap existed keep their recorded silence and byte-identical part identity; Create defaults them
/// to the new conversion pauses. Per-chunk leveling defaults to off in this record shape, so
/// checkpoints written before it existed keep their historical part identity; Create defaults it
/// to on for new conversions. Target loudness defaults to the legacy -20 LUFS in this record
/// shape so old checkpoints keep their exact identity; Create defaults it to -17 LUFS. The
/// synthesis verification mode defaults to <c>flagged</c> in this record shape, so a checkpoint
/// written before the audit existed resumes with the flagged mode; it never takes part in the
/// exported part identity, because verification shaped no encode.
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
    int ChapterGapMs = 0,
    int HeadingGapMs = 0,
    int SceneBreakGapMs = 0,
    bool PerChunkLevelingEnabled = false,
    int RoleSwitchGapMs = 0,
    double TargetLoudnessLufs = -20.0,
    string VerifySynthesis = "flagged")
{
    public const string OpusContainer = "ogg_opus";

    public const string M4bContainer = "m4b_aac";

    public const string VbrRateControl = "vbr";

    public const string CbrRateControl = "cbr";

    public const string MonoChannels = "mono";

    public const string NumericNamingScheme = "numeric";

    public const int NumericNamingWidth = 6;

    public const int NamingChapterStep = 100;

    public const int MinimumBitrateBps = 12000;

    public const double MinimumTargetLoudnessLufs = -24.0;

    public const double MaximumTargetLoudnessLufs = -12.0;

    public const double LegacyTargetLoudnessLufs = -20.0;

    public const double DefaultTargetLoudnessLufs = -17.0;

    public const string VerifyOff = "off";

    public const string VerifyFlagged = "flagged";

    public const string VerifyLocal = "local";

    public const int MaximumBitrateBps = 256000;

    public const int MinimumCompressionLevel = 0;

    public const int MaximumCompressionLevel = 10;

    public const int MinimumGapMs = 0;

    public const int MaximumGapMs = 1000;

    public const int DefaultSentenceGapMs = 280;

    public const int DefaultParagraphGapMs = 650;

    public const int MaximumChapterGapMs = 10000;

    public const int DefaultChapterGapMs = 1500;

    public const int MaximumHeadingGapMs = 10000;

    public const int DefaultHeadingGapMs = 1200;

    public const int MaximumSceneBreakGapMs = 10000;

    public const int DefaultSceneBreakGapMs = 2000;

    public const int DefaultRoleSwitchGapMs = 180;

    /// <summary>Builds the one v1 output policy from the configured encode, gap, and chain values.</summary>
    public static OutputPolicy Create(
        int nominalBitrateBps,
        int compressionLevel,
        int sentenceGapMs = DefaultSentenceGapMs,
        int paragraphGapMs = DefaultParagraphGapMs,
        bool equalizerEnabled = true,
        bool deEsserEnabled = true,
        bool compressorEnabled = true,
        bool silenceRemovalEnabled = true,
        bool normalizeEnabled = true,
        bool fadeInEnabled = true,
        int chapterGapMs = DefaultChapterGapMs,
        int headingGapMs = DefaultHeadingGapMs,
        int sceneBreakGapMs = DefaultSceneBreakGapMs,
        int roleSwitchGapMs = DefaultRoleSwitchGapMs,
        bool perChunkLevelingEnabled = true,
        double targetLoudnessLufs = DefaultTargetLoudnessLufs,
        string verifySynthesis = VerifyFlagged,
        string container = OpusContainer)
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
        ArgumentOutOfRangeException.ThrowIfLessThan(headingGapMs, MinimumGapMs, nameof(headingGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(headingGapMs, MaximumHeadingGapMs, nameof(headingGapMs));
        ArgumentOutOfRangeException.ThrowIfLessThan(sceneBreakGapMs, MinimumGapMs, nameof(sceneBreakGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sceneBreakGapMs, MaximumSceneBreakGapMs, nameof(sceneBreakGapMs));
        ArgumentOutOfRangeException.ThrowIfLessThan(roleSwitchGapMs, MinimumGapMs, nameof(roleSwitchGapMs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(roleSwitchGapMs, MaximumGapMs, nameof(roleSwitchGapMs));
        if (!double.IsFinite(targetLoudnessLufs))
            throw new ArgumentOutOfRangeException(nameof(targetLoudnessLufs), targetLoudnessLufs, null);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            targetLoudnessLufs, MinimumTargetLoudnessLufs, nameof(targetLoudnessLufs));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            targetLoudnessLufs, MaximumTargetLoudnessLufs, nameof(targetLoudnessLufs));
        if (verifySynthesis is not (VerifyOff or VerifyFlagged or VerifyLocal))
            throw new ArgumentOutOfRangeException(nameof(verifySynthesis), verifySynthesis, null);
        if (container is not (OpusContainer or M4bContainer))
            throw new ArgumentOutOfRangeException(nameof(container), container, null);
        return new OutputPolicy(
            container,
            container == M4bContainer ? CbrRateControl : VbrRateControl,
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
            chapterGapMs,
            headingGapMs,
            sceneBreakGapMs,
            perChunkLevelingEnabled,
            roleSwitchGapMs,
            targetLoudnessLufs,
            verifySynthesis);
    }

    /// <summary>Whether this policy exports one M4B book instead of Ogg Opus parts.</summary>
    public bool IsM4bAac => Container == M4bContainer;

    /// <summary>The silence after a chunk with this seam: the chapter gap after a chapter's last chunk, the heading gap after a chapter heading, the scene-break gap after an ornament, the paragraph gap after a paragraph break, the sentence gap after a sentence end, the role-switch gap after a mid-sentence speaker change, and no gap after anything else.</summary>
    public int GapAfterMs(SeamClass seam) => seam switch
    {
        SeamClass.Chapter => ChapterGapMs,
        SeamClass.Heading => HeadingGapMs,
        SeamClass.SceneBreak => SceneBreakGapMs,
        SeamClass.Paragraph => ParagraphGapMs,
        SeamClass.Sentence => SentenceGapMs,
        SeamClass.RoleSwitch => RoleSwitchGapMs,
        _ => 0,
    };
}
