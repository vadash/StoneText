using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The configuration file exchange at the file seam: export writes a portable document that
/// strict loading and relaxed import preserve, atomic replacement leaves no temporary file,
/// and every read or JSON failure names the picked path.
/// </summary>
public sealed class ConfigExchangeTests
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
        Voices: [new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: "narration")],
        RememberedVoices: [new RememberedVoice("narrator", "edge", "en-US-AvaNeural")]);

    [Fact]
    public void Export_writes_a_portable_configuration_that_loads_equivalently()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export");
        AppConfig config = Config(directory);

        ConfigExchange.Export(config, ConfigStore.PathFor(directory));

        AssertEquivalent(config, ConfigStore.Load(directory));
    }

    [Fact]
    public void Exported_configuration_imports_equivalently_and_keeps_the_current_data_root()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export-import");
        string path = Path.Combine(directory, "exported.json");
        AppConfig config = Config(directory);
        AppConfig current = Config(directory) with
        {
            DataRoot = Path.Combine(directory, "current-data"),
            EdgeConcurrency = 1,
            Voices = [],
            RememberedVoices = [],
        };

        ConfigExchange.Export(config, path);
        ConfigImport imported = ConfigExchange.Import(path, current);

        Assert.Equal(27, imported.Applied);
        Assert.Equal(0, imported.Kept);
        Assert.Equal(2, imported.Ignored);
        AssertEquivalent(config with { DataRoot = current.DataRoot }, imported.Config);
    }

    [Fact]
    public void Export_atomically_replaces_the_previous_configuration()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export-overwrite");
        string path = ConfigStore.PathFor(directory);
        File.WriteAllText(path, "previous bytes");
        AppConfig config = Config(directory) with { EdgeConcurrency = 6 };

        ConfigExchange.Export(config, path);

        AssertEquivalent(config, ConfigStore.Load(directory));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void Import_reads_the_file_and_returns_the_merge_counts()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-import");
        string path = Path.Combine(directory, "imported.json");
        File.WriteAllText(
            path,
            """
            {
              "schema_version": 4,
              "data_root": "D:/another-install",
              "edge": { "concurrency": 8 },
              "phonon": { "device": "cpu", "cpu_threads": -1, "gpu_requests": 2 },
              "omnivoice": { "gpu_requests": 2 },
              "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 0, "paragraph_gap_ms": 1000 },
              "log": { "level": "warning" },
              "voices": [ { "provider": "edge", "voice_id": "en-US-AvaNeural", "banned": true } ],
              "remembered_voices": [
                { "role": "unknown-speaker", "provider": "edge", "voice_id": "en-US-GuyNeural" }
              ]
            }
            """);

        AppConfig current = Config(directory);
        ConfigImport imported = ConfigExchange.Import(path, current);

        Assert.Equal(13, imported.Applied);
        Assert.Equal(14, imported.Kept);
        Assert.Equal(2, imported.Ignored);
        Assert.Equal(8, imported.Config.EdgeConcurrency);
        Assert.Equal(LogLevelSetting.Warning, imported.Config.LogLevel);
        Assert.Equal(0, imported.Config.SentenceGapMs);
        Assert.Equal(1000, imported.Config.ParagraphGapMs);
        Assert.Equal(current.DataRoot, imported.Config.DataRoot);
        Assert.Equal(new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: null), Assert.Single(imported.Config.Voices));
        Assert.Equal(
            new RememberedVoice("unknown-speaker", "edge", "en-US-GuyNeural"),
            Assert.Single(imported.Config.RememberedVoices));
    }

    [Fact]
    public void A_missing_import_file_names_the_path()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-missing");
        string path = Path.Combine(directory, "absent.json");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
            () => ConfigExchange.Import(path, Config(directory)));

        Assert.Contains(path, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_import_json_names_the_path()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-broken");
        string path = Path.Combine(directory, "broken.json");
        File.WriteAllText(path, "{ not json");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
            () => ConfigExchange.Import(path, Config(directory)));

        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", error.Message, StringComparison.Ordinal);
    }

    private static void AssertEquivalent(AppConfig expected, AppConfig actual)
    {
        Assert.Equal(
            expected with { Voices = actual.Voices, RememberedVoices = actual.RememberedVoices },
            actual);
        Assert.Equal(expected.Voices, actual.Voices);
        Assert.Equal(expected.RememberedVoices, actual.RememberedVoices);
    }
}
