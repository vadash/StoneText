namespace StoneText.App.Persistence;

/// <summary>Validated <c>config.json</c> values. Every numeric field is required; the six chain
/// toggles are the exception: a document written before they existed reads as on with no
/// migration write, so existing installs keep today's chain behavior until edited. The
/// <c>llm</c> section is the same kind of exception: a document without it reads as
/// concurrency 4, streaming off. The chapter, heading, scene-break, and role-switch gaps are the
/// same kind of exception: a document without them reads as 1500, 1200, 2000, and 180 ms, the
/// pauses new conversions add after each chapter, chapter heading, scene break, and mid-sentence
/// speaker change. The <c>stt</c> section is the same
/// kind again: a document without it reads as batch size 4, an 800 ms pause split, the top 5
/// speakers with at least 5 clips each, and at most 50 clips. The top-level
/// <c>verify_synthesis</c> setting is the same kind again: a document without it reads as
/// <c>flagged</c>, auditing only edge-rate or quality-retried chunks after synthesis. The
/// <c>export.container</c> setting is the same kind again: a document without it reads as
/// <c>ogg_opus</c>, so existing installs keep the Ogg Opus export until edited.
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
    bool OnlineStreamingEnabled = false,
    int ChapterGapMs = 1500,
    int SttBatchSize = 4,
    int SpeakerPauseSplitMs = 800,
    int TopSpeakers = 5,
    int MinClipsPerSpeaker = 5,
    int MaxClipsPerSpeaker = 50,
    int HeadingGapMs = 1200,
    int SceneBreakGapMs = 2000,
    int RoleSwitchGapMs = 180,
    VerifySynthesisMode VerifySynthesis = VerifySynthesisMode.Flagged,
    string ExportContainer = "ogg_opus");