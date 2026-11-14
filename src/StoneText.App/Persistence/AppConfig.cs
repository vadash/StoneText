namespace StoneText.App.Persistence;

/// <summary>Validated <c>config.json</c> values. Every numeric field is required; the six chain
/// toggles are the exception: a document written before they existed reads as on with no
/// migration write, so existing installs keep today's chain behavior until edited. The
/// <c>llm</c> section is the same kind of exception: a document without it reads as
/// concurrency 4, QA on, streaming off. The chapter gap is the same kind of exception: a
/// document without it reads as 5000 ms, the pause new conversions add after each chapter.
/// </summary>
public sealed record AppConfig(
    string DataRoot,
    int EdgeConcurrency,
    int PhononCpuThreads,
    int PhononGpuRequests,
    PhononDevice PhononDevice,
    int OmniVoiceGpuRequests,
    int ExportConcurrency,
    int ExportBitrateBps,
    int ExportCompressionLevel,
    int SentenceGapMs,
    int ParagraphGapMs,
    LogLevelSetting LogLevel,
    IReadOnlyList<VoicePreference> Voices,
    IReadOnlyList<RememberedVoice> RememberedVoices,
    bool EqualizerEnabled = true,
    bool DeEsserEnabled = true,
    bool CompressorEnabled = true,
    bool SilenceRemovalEnabled = true,
    bool NormalizeEnabled = true,
    bool FadeInEnabled = true,
    int LlmConcurrency = 4,
    bool OnlineQaEnabled = true,
    bool OnlineStreamingEnabled = false,
    int ChapterGapMs = 5000);