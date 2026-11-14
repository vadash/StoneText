using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The configuration file exchange at the file seam: export writes a schema-8 document with an
/// empty <c>data_root</c> and carries the voice and remembered-voice records, import delegates to
/// the relaxed merge and keeps its counts, and every read or JSON failure names the picked path.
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
    public void Export_writes_schema_eight_with_an_empty_data_root_and_the_voice_records()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export");
        string path = Path.Combine(directory, "stonetext-config.json");

        ConfigExchange.Export(Config(directory), path);

        string text = File.ReadAllText(path);
        Assert.Contains("\"schema_version\": 8", text, StringComparison.Ordinal);
        Assert.Contains("\"data_root\": \"\"", text, StringComparison.Ordinal);
        Assert.Contains("\"voice_id\": \"en-US-AvaNeural\"", text, StringComparison.Ordinal);
        Assert.Contains("\"banned\": true", text, StringComparison.Ordinal);
        Assert.Contains("\"note\": \"narration\"", text, StringComparison.Ordinal);
        Assert.Contains("\"remembered_voices\": [", text, StringComparison.Ordinal);
        Assert.Contains("\"role\": \"narrator\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportJson_is_the_content_of_the_exported_file()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export-json");
        string path = Path.Combine(directory, "stonetext-config.json");

        ConfigExchange.Export(Config(directory), path);

        Assert.Equal(ConfigExchange.ExportJson(Config(directory)) + "\n", File.ReadAllText(path));
    }

    [Fact]
    public void Export_overwrites_the_previous_file_atomically()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export-overwrite");
        string path = Path.Combine(directory, "stonetext-config.json");
        File.WriteAllText(path, "previous bytes");
        AppConfig config = Config(directory) with { EdgeConcurrency = 6 };

        ConfigExchange.Export(config, path);

        string exported = File.ReadAllText(path);
        Assert.DoesNotContain("previous bytes", exported, StringComparison.Ordinal);
        Assert.Contains("\"concurrency\": 6", exported, StringComparison.Ordinal);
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

        ConfigImport imported = ConfigExchange.Import(path, Config(directory));

        Assert.Equal(13, imported.Applied);
        Assert.Equal(10, imported.Kept);
        Assert.Equal(2, imported.Ignored);
        Assert.Equal(8, imported.Config.EdgeConcurrency);
        Assert.Equal(LogLevelSetting.Warning, imported.Config.LogLevel);
        Assert.Equal(0, imported.Config.SentenceGapMs);
        Assert.Equal(1000, imported.Config.ParagraphGapMs);
        Assert.Equal(Config(directory).DataRoot, imported.Config.DataRoot);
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
}
