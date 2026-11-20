using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The STT settings at the Settings screen seam: the five rows seed from the loaded config, an
/// edit commits through the validated document and names the restart, and an out-of-range value
/// surfaces the store's own field message while the file keeps its previous bytes.
/// </summary>
public sealed class SttSettingsTests
{
    private static AppConfig Config(string directory) => new(
        Path.Combine(directory, "data"),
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
        RememberedVoices: Array.Empty<RememberedVoice>(),
        LlmConcurrency: 4,
        ChapterGapMs: 5000);

    private static SettingsViewModel Saved(string directory)
    {
        ConfigStore.Save(
            Config(directory) with
            {
                SttBatchSize = 6,
                SpeakerPauseSplitMs = 500,
                TopSpeakers = 3,
                MinClipsPerSpeaker = 4,
                MaxClipsPerSpeaker = 40,
            },
            directory);
        return new SettingsViewModel(
            new ConfigDocument(ConfigStore.Load(directory), directory), TestSettings.Topology);
    }

    [Fact]
    public void Stt_settings_seed_from_the_loaded_config()
    {
        SettingsViewModel settings = Saved(WorkPaths.NewCaseDirectory("stt-settings-seed"));

        Assert.Equal("6", settings.SttBatchSize);
        Assert.Equal("500", settings.SpeakerPauseSplitMs);
        Assert.Equal("3", settings.TopSpeakers);
        Assert.Equal("4", settings.MinClipsPerSpeaker);
        Assert.Equal("40", settings.MaxClipsPerSpeaker);
    }

    [Fact]
    public void Stt_setting_commit_writes_the_file_and_states_the_restart_requirement()
    {
        string directory = WorkPaths.NewCaseDirectory("stt-settings-commit");
        SettingsViewModel settings = Saved(directory);

        settings.SttBatchSize = "7";
        settings.SpeakerPauseSplitMs = "1200";
        settings.TopSpeakers = "4";
        settings.MinClipsPerSpeaker = "6";
        settings.MaxClipsPerSpeaker = "60";
        settings.Commit();

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(7, saved.SttBatchSize);
        Assert.Equal(1200, saved.SpeakerPauseSplitMs);
        Assert.Equal(4, saved.TopSpeakers);
        Assert.Equal(6, saved.MinClipsPerSpeaker);
        Assert.Equal(60, saved.MaxClipsPerSpeaker);
    }

    [Fact]
    public void Stt_out_of_range_commit_is_refused_and_keeps_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("stt-settings-refuse");
        SettingsViewModel settings = Saved(directory);
        string path = Path.Combine(directory, "config.json");
        byte[] before = File.ReadAllBytes(path);

        settings.SttBatchSize = "9";
        settings.Commit();

        Assert.Contains("stt.batch_size", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}
