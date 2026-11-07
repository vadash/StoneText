namespace StoneText.App.Persistence;

/// <summary>Validated <c>config.json</c> values. Every numeric field is required; the six chain
/// toggles are the exception: a document written before they existed reads as on with no
/// migration write, so existing installs keep today's chain behavior until edited.</summary>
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
    bool FadeInEnabled = true);