using StoneText.App.Persistence;
using StoneText.App.ProcessControl;
using StoneText.App.ViewModels;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// A real Settings screen for tests that only need the shell to exist: a config record for the
/// case directory and a fixed six-core, two-thread topology, so automatic resolves to ten threads
/// on every machine. The document owns the record and the writes, exactly as at startup.
/// </summary>
internal static class TestSettings
{
    internal static readonly ProcessorTopology Topology = new(
        0,
        [
            new ProcessorCore(0, 0b11L),
            new ProcessorCore(1, 0b1100L),
            new ProcessorCore(2, 0b110000L),
            new ProcessorCore(3, 0b11000000L),
            new ProcessorCore(4, 0b1100000000L),
            new ProcessorCore(5, 0b110000000000L),
        ]);

    internal static ConfigDocument Document(string appDirectory) => new(Config(appDirectory), appDirectory);

    internal static AppConfig Config(string appDirectory) => new(
        Path.Combine(appDirectory, "data"),
        EdgeConcurrency: 2,
        PhononCpuThreads: -1,
        PhononGpuRequests: 2,
        PhononDevice.Cpu,
        OmniVoiceGpuRequests: 2,
        ExportConcurrency: 4,
        ExportBitrateBps: 48_000,
        ExportCompressionLevel: 7,
        SentenceGapMs: 200,
        ParagraphGapMs: 600,
        LogLevel: LogLevelSetting.Error,
        Voices: Array.Empty<VoicePreference>(),
        RememberedVoices: Array.Empty<RememberedVoice>());

    internal static SettingsViewModel For(string appDirectory) => new(Document(appDirectory), Topology);
}
