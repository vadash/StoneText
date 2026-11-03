using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The config.json field contract at schema 5: both phonon device shapes load, every request
/// width is bounded, the log level is required, and the shipped sample loads with the
/// documented values.
/// </summary>
public sealed class ConfigStoreTests
{
    private const string DefaultPhonon = """{ "device": "cpu", "cpu_threads": -1, "gpu_requests": 2 }""";

    [Fact]
    public void Missing_phonon_device_is_rejected_by_field()
    {
        string directory = WriteConfig("""{ "cpu_threads": -1, "gpu_requests": 2 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("phonon.device is not set", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_phonon_device_is_rejected_by_field()
    {
        string directory = WriteConfig("""{ "device": "vulkan", "cpu_threads": -1, "gpu_requests": 2 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("phonon.device must be 'cpu' or 'cuda'", error.Message, StringComparison.Ordinal);
        Assert.Contains("vulkan", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "device": "cpu", "cpu_threads": -1, "gpu_requests": 2 }""", PhononDevice.Cpu)]
    [InlineData("""{ "device": "cuda", "cpu_threads": -1, "gpu_requests": 2 }""", PhononDevice.Cuda)]
    public void Phonon_device_shape_loads_with_all_fields(string phonon, PhononDevice expectedDevice)
    {
        string directory = WriteConfig(phonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(
            new AppConfig("C:/stonetext-data", 2, -1, 2, expectedDevice, 2, 4, 48000, 7, LogLevelSetting.Error),
            config);
    }

    [Fact]
    public void Cpu_threads_minus_one_parses_as_automatic()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(-1, config.PhononCpuThreads);
    }

    [Theory]
    [InlineData("edge", """{ "concurrency": 0 }""", "edge.concurrency")]
    [InlineData("edge", """{ "concurrency": 17 }""", "edge.concurrency")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": 0, "gpu_requests": 2 }""", "phonon.cpu_threads")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": -2, "gpu_requests": 2 }""", "phonon.cpu_threads")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": -1, "gpu_requests": 0 }""", "phonon.gpu_requests")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": -1, "gpu_requests": 5 }""", "phonon.gpu_requests")]
    [InlineData("omnivoice", """{ "gpu_requests": 0 }""", "omnivoice.gpu_requests")]
    [InlineData("omnivoice", """{ "gpu_requests": 5 }""", "omnivoice.gpu_requests")]
    [InlineData("export", """{ "concurrency": 0, "bitrate_bps": 48000, "compression_level": 7 }""", "export.concurrency")]
    [InlineData("export", """{ "concurrency": 17, "bitrate_bps": 48000, "compression_level": 7 }""", "export.concurrency")]
    public void Out_of_range_width_is_rejected_by_field(string section, string body, string field)
    {
        string directory = section switch
        {
            "edge" => WriteConfig(DefaultPhonon, edge: body),
            "phonon" => WriteConfig(body),
            "omnivoice" => WriteConfig(DefaultPhonon, omniVoice: body),
            _ => WriteConfig(DefaultPhonon, export: body),
        };

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Shipped_sample_is_schema_5_and_loads()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-sample");
        File.Copy(
            Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "config.json"),
            Path.Combine(directory, "config.json"));

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(
            new AppConfig(
                Path.Combine(directory, "data"), 10, -1, 2, PhononDevice.Cpu, 2, 4, 48000, 7, LogLevelSetting.Error),
            config);
    }

    [Fact]
    public void Schema_four_is_refused_by_name_with_the_new_shape()
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 4);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("schema 4", error.Message, StringComparison.Ordinal);
        Assert.Contains("log.level", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_log_level_is_rejected_by_field()
    {
        string directory = WriteConfig(DefaultPhonon, log: """{ }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("log.level", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_log_section_is_rejected_by_field()
    {
        string directory = WriteConfig(DefaultPhonon, log: null);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("log.level", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_log_level_is_rejected_by_field()
    {
        string directory = WriteConfig(DefaultPhonon, log: """{ "level": "verbose" }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("log.level", error.Message, StringComparison.Ordinal);
        Assert.Contains("verbose", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_schema_is_refused()
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 7);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("7", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_data_root_uses_the_data_folder_beside_the_application()
    {
        string directory = WriteConfig(DefaultPhonon, dataRoot: "");

        AppConfig config = ConfigStore.Load(directory);

        string expected = Path.Combine(directory, "data");
        Assert.Equal(expected, config.DataRoot);
        Assert.True(Directory.Exists(expected), $"the portable data folder was not created: {expected}");
    }

    [Fact]
    public void Relative_data_root_is_rejected()
    {
        string directory = WriteConfig(DefaultPhonon, dataRoot: "data");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("data_root must be an absolute path", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_then_load_round_trips_the_full_record()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-save");
        AppConfig config = new(
            Path.Combine(directory, "data"),
            EdgeConcurrency: 3,
            PhononCpuThreads: -1,
            PhononGpuRequests: 4,
            PhononDevice: PhononDevice.Cuda,
            OmniVoiceGpuRequests: 1,
            ExportConcurrency: 5,
            ExportBitrateBps: 96_000,
            ExportCompressionLevel: 3,
            LogLevel: LogLevelSetting.Debug);

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(config, loaded);
        Assert.Equal(LogLevelSetting.Debug, loaded.LogLevel);
    }

    [Theory]
    [InlineData("edge.concurrency", 0)]
    [InlineData("edge.concurrency", 17)]
    [InlineData("phonon.cpu_threads", 0)]
    [InlineData("phonon.cpu_threads", -2)]
    [InlineData("phonon.gpu_requests", 0)]
    [InlineData("phonon.gpu_requests", 5)]
    [InlineData("omnivoice.gpu_requests", 0)]
    [InlineData("omnivoice.gpu_requests", 5)]
    [InlineData("export.concurrency", 0)]
    [InlineData("export.concurrency", 17)]
    public void Save_refuses_an_out_of_range_field_by_name_without_touching_the_file(string field, int value)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-save-range");
        ConfigStore.Save(ValidConfig(directory), directory);
        string path = Path.Combine(directory, "config.json");
        byte[] before = File.ReadAllBytes(path);

        AppConfig invalid = field switch
        {
            "edge.concurrency" => ValidConfig(directory) with { EdgeConcurrency = value },
            "phonon.cpu_threads" => ValidConfig(directory) with { PhononCpuThreads = value },
            "phonon.gpu_requests" => ValidConfig(directory) with { PhononGpuRequests = value },
            "omnivoice.gpu_requests" => ValidConfig(directory) with { OmniVoiceGpuRequests = value },
            _ => ValidConfig(directory) with { ExportConcurrency = value },
        };
        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Save(invalid, directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Failed_write_surfaces_the_failure_and_leaves_the_previous_file_intact()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-save-io");
        ConfigStore.Save(ValidConfig(directory), directory);
        string path = Path.Combine(directory, "config.json");
        byte[] before = File.ReadAllBytes(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
                () => ConfigStore.Save(ValidConfig(directory) with { EdgeConcurrency = 5 }, directory));
            Assert.Contains(path, error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    private static AppConfig ValidConfig(string directory) => new(
        Path.Combine(directory, "data"),
        EdgeConcurrency: 2,
        PhononCpuThreads: -1,
        PhononGpuRequests: 2,
        PhononDevice: PhononDevice.Cpu,
        OmniVoiceGpuRequests: 2,
        ExportConcurrency: 4,
        ExportBitrateBps: 48_000,
        ExportCompressionLevel: 7,
        LogLevel: LogLevelSetting.Error);

    private static string WriteConfig(
        string phonon,
        string dataRoot = "C:/stonetext-data",
        int schemaVersion = 5,
        string edge = """{ "concurrency": 2 }""",
        string omniVoice = """{ "gpu_requests": 2 }""",
        string export = """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }""",
        string? log = """{ "level": "error" }""")
    {
        string directory = WorkPaths.NewCaseDirectory("config-store");
        string logSuffix = log is null ? "" : $",\n  \"log\": {log}";
        File.WriteAllText(
            Path.Combine(directory, "config.json"),
            $$"""
            {
              "schema_version": {{schemaVersion}},
              "data_root": "{{dataRoot}}",
              "edge": {{edge}},
              "phonon": {{phonon}},
              "omnivoice": {{omniVoice}},
              "export": {{export}}{{logSuffix}}
            }
            """);
        return directory;
    }
}
