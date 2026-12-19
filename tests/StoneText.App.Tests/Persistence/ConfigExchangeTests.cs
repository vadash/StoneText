using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The configuration file exchange at the file seam: export atomically writes a portable document,
/// import reads one picked file, and every read or JSON failure names the picked path.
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
    public void Export_atomically_writes_a_portable_configuration()
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-export");
        string path = ConfigStore.PathFor(directory);
        File.WriteAllText(path, "previous bytes");
        AppConfig config = Config(directory) with { EdgeConcurrency = 6 };

        ConfigExchange.Export(config, path);

        AssertEquivalent(
            config with { DataRoot = Path.Combine(directory, "data") },
            ConfigStore.Load(directory));
        Assert.Contains("\"data_root\": \"\"", File.ReadAllText(path), StringComparison.Ordinal);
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
              "edge": { "concurrency": 8 }
            }
            """);

        AppConfig current = Config(directory);
        ConfigImport imported = ConfigExchange.Import(path, current);

        Assert.Equal(1, imported.Applied);
        Assert.True(imported.Kept > 0);
        Assert.Equal(2, imported.Ignored);
        Assert.Equal(8, imported.Config.EdgeConcurrency);
        Assert.Equal(current.ExportBitrateBps, imported.Config.ExportBitrateBps);
        Assert.Equal(current.DataRoot, imported.Config.DataRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_import_file_names_the_path(bool malformed)
    {
        string directory = WorkPaths.NewCaseDirectory("config-exchange-unreadable");
        string path = Path.Combine(directory, malformed ? "broken.json" : "absent.json");
        if (malformed)
            File.WriteAllText(path, "{ not json");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
            () => ConfigExchange.Import(path, Config(directory)));

        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        if (malformed)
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
