using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The config.json field contract: a missing or unknown phonon.device fails bootstrap by name,
/// and both supported runtime variants load.
/// </summary>
public sealed class ConfigStoreTests
{
    [Fact]
    public void Missing_phonon_device_is_rejected_by_field()
    {
        string directory = WriteConfig("""{ "concurrency": 4 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("phonon.device is not set", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_phonon_device_is_rejected_by_field()
    {
        string directory = WriteConfig("""{ "concurrency": 4, "device": "vulkan" }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("phonon.device must be 'cpu' or 'cuda'", error.Message, StringComparison.Ordinal);
        Assert.Contains("vulkan", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cpu_phonon_device_loads_with_all_fields()
    {
        string directory = WriteConfig("""{ "concurrency": 4, "device": "cpu" }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(
            new AppConfig("C:/stonetext-data", 2, 4, PhononDevice.Cpu, 4, 48000, 7),
            config);
    }

    [Fact]
    public void Cuda_phonon_device_loads()
    {
        string directory = WriteConfig("""{ "concurrency": 4, "device": "cuda" }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(PhononDevice.Cuda, config.PhononDevice);
    }

    [Fact]
    public void Empty_data_root_uses_the_data_folder_beside_the_application()
    {
        string directory = WriteConfig("""{ "concurrency": 4, "device": "cpu" }""", dataRoot: "");

        AppConfig config = ConfigStore.Load(directory);

        string expected = Path.Combine(directory, "data");
        Assert.Equal(expected, config.DataRoot);
        Assert.True(Directory.Exists(expected), $"the portable data folder was not created: {expected}");
    }

    [Fact]
    public void Relative_data_root_is_rejected()
    {
        string directory = WriteConfig("""{ "concurrency": 4, "device": "cpu" }""", dataRoot: "data");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("data_root must be an absolute path", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    private static string WriteConfig(string phonon, string dataRoot = "C:/stonetext-data")
    {
        string directory = WorkPaths.NewCaseDirectory("config-store");
        File.WriteAllText(
            Path.Combine(directory, "config.json"),
            $$"""
            {
              "schema_version": 3,
              "data_root": "{{dataRoot}}",
              "edge": { "concurrency": 2 },
              "phonon": {{phonon}},
              "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }
            }
            """);
        return directory;
    }
}
