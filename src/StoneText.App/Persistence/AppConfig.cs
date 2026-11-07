namespace StoneText.App.Persistence;

/// <summary>Validated <c>config.json</c> values. No hidden defaults exist; every field is required.</summary>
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
    IReadOnlyList<RememberedVoice> RememberedVoices);
