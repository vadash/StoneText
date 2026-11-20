using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The STT settings at the config seam: the five values default when the section is absent, round
/// trip through save and load, refuse out-of-range widths by field name, and import applies them
/// while a missing section keeps the running values.
/// </summary>
public sealed partial class ConfigStoreTests
{
    [Fact]
    public void Stt_settings_load_their_defaults_when_the_section_is_absent()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(4, config.SttBatchSize);
        Assert.Equal(800, config.SpeakerPauseSplitMs);
        Assert.Equal(5, config.TopSpeakers);
        Assert.Equal(5, config.MinClipsPerSpeaker);
        Assert.Equal(50, config.MaxClipsPerSpeaker);
    }

    [Fact]
    public void Stt_settings_round_trip_through_save_and_load()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-stt");
        AppConfig config = ValidConfig(directory) with
        {
            SttBatchSize = 6,
            SpeakerPauseSplitMs = 500,
            TopSpeakers = 3,
            MinClipsPerSpeaker = 4,
            MaxClipsPerSpeaker = 40,
        };

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(6, loaded.SttBatchSize);
        Assert.Equal(500, loaded.SpeakerPauseSplitMs);
        Assert.Equal(3, loaded.TopSpeakers);
        Assert.Equal(4, loaded.MinClipsPerSpeaker);
        Assert.Equal(40, loaded.MaxClipsPerSpeaker);
        Assert.Contains("\"stt\": {", File.ReadAllText(Path.Combine(directory, "config.json")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stt.batch_size", 0)]
    [InlineData("stt.batch_size", 9)]
    [InlineData("stt.pause_split_ms", 299)]
    [InlineData("stt.pause_split_ms", 1501)]
    [InlineData("stt.top_speakers", 0)]
    [InlineData("stt.top_speakers", 21)]
    [InlineData("stt.min_clips_per_speaker", 0)]
    [InlineData("stt.min_clips_per_speaker", 51)]
    [InlineData("stt.max_clips_per_speaker", 0)]
    [InlineData("stt.max_clips_per_speaker", 201)]
    public void Stt_out_of_range_setting_is_refused_by_field(string field, int value)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-stt-range");
        ConfigStore.Save(ValidConfig(directory), directory);
        string path = Path.Combine(directory, "config.json");
        byte[] before = File.ReadAllBytes(path);
        AppConfig invalid = field switch
        {
            "stt.batch_size" => ValidConfig(directory) with { SttBatchSize = value },
            "stt.pause_split_ms" => ValidConfig(directory) with { SpeakerPauseSplitMs = value },
            "stt.top_speakers" => ValidConfig(directory) with { TopSpeakers = value },
            "stt.min_clips_per_speaker" => ValidConfig(directory) with { MinClipsPerSpeaker = value },
            _ => ValidConfig(directory) with { MaxClipsPerSpeaker = value },
        };

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
            () => ConfigStore.Save(invalid, directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Stt_import_applies_the_section()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-stt-import");

        ConfigImport imported = ConfigStore.Import(
            """{ "stt": { "batch_size": 6, "pause_split_ms": 500, "top_speakers": 3, "min_clips_per_speaker": 4, "max_clips_per_speaker": 40 } }""",
            ValidConfig(directory));

        Assert.Equal(5, imported.Applied);
        Assert.Equal(6, imported.Config.SttBatchSize);
        Assert.Equal(500, imported.Config.SpeakerPauseSplitMs);
        Assert.Equal(3, imported.Config.TopSpeakers);
        Assert.Equal(4, imported.Config.MinClipsPerSpeaker);
        Assert.Equal(40, imported.Config.MaxClipsPerSpeaker);
    }

    [Fact]
    public void Stt_import_keeps_the_running_values_when_the_section_is_absent()
    {
        AppConfig current = ValidConfig(WorkPaths.NewCaseDirectory("config-store-stt-keep")) with
        {
            SttBatchSize = 7,
            SpeakerPauseSplitMs = 900,
            TopSpeakers = 4,
            MinClipsPerSpeaker = 6,
            MaxClipsPerSpeaker = 60,
        };

        ConfigImport imported = ConfigStore.Import("""{ "edge": { "concurrency": 3 } }""", current);

        Assert.Equal(7, imported.Config.SttBatchSize);
        Assert.Equal(900, imported.Config.SpeakerPauseSplitMs);
        Assert.Equal(4, imported.Config.TopSpeakers);
        Assert.Equal(6, imported.Config.MinClipsPerSpeaker);
        Assert.Equal(60, imported.Config.MaxClipsPerSpeaker);
    }
}
