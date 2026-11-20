using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The config.json field contract at schema 8: both phonon device shapes load, every request
/// width is bounded, the log level is required, remembered static voices round-trip and are
/// strictly validated, and the shipped sample loads with the documented values.
/// </summary>
public sealed partial class ConfigStoreTests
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
            new AppConfig(
                "C:/stonetext-data", 2, -1, 2, expectedDevice, 2, 4, 48000, 7, 200, 600,
                LogLevelSetting.Error, Array.Empty<VoicePreference>(), Array.Empty<RememberedVoice>(),
                ChapterGapMs: 5000),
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

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1000, 1000)]
    public void Gap_values_at_the_edges_load(int sentence, int paragraph)
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: $$"""{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": {{sentence}}, "paragraph_gap_ms": {{paragraph}} }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(sentence, config.SentenceGapMs);
        Assert.Equal(paragraph, config.ParagraphGapMs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    [InlineData(10000)]
    public void Chapter_gap_values_at_the_edges_load(int chapter)
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: $$"""{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "chapter_gap_ms": {{chapter}} }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(chapter, config.ChapterGapMs);
    }

    [Fact]
    public void Missing_chapter_gap_loads_the_5000_ms_default()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(5000, config.ChapterGapMs);
    }

    [Fact]
    public void Save_round_trips_the_chapter_gap()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-chapter-gap");
        AppConfig config = ValidConfig(directory) with { ChapterGapMs = 3000 };

        ConfigStore.Save(config, directory);

        Assert.Equal(3000, ConfigStore.Load(directory).ChapterGapMs);
    }

    [Theory]
    [InlineData(-1, 600, "export.sentence_gap_ms")]
    [InlineData(1001, 600, "export.sentence_gap_ms")]
    [InlineData(200, -1, "export.paragraph_gap_ms")]
    [InlineData(200, 1001, "export.paragraph_gap_ms")]
    public void Out_of_range_gap_is_rejected_by_field(int sentence, int paragraph, string field)
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: $$"""{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": {{sentence}}, "paragraph_gap_ms": {{paragraph}} }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10001)]
    public void Out_of_range_chapter_gap_is_rejected_by_field(int chapter)
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: $$"""{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "chapter_gap_ms": {{chapter}} }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("export.chapter_gap_ms", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }
    [Fact]
    public void Shipped_sample_is_schema_8_and_loads()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-sample");
        File.Copy(
            Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "config.json"),
            Path.Combine(directory, "config.json"));

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(
            new AppConfig(
                Path.Combine(directory, "data"), 8, -1, 1, PhononDevice.Cpu, 1, 4, 48000, 7, 200, 600,
                LogLevelSetting.Error, Array.Empty<VoicePreference>(), Array.Empty<RememberedVoice>(),
                ChapterGapMs: 5000),
            config);
    }

    [Fact]
    public void Schema_five_is_refused_with_the_one_line_edit_to_schema_eight()
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 5);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("schema 5", error.Message, StringComparison.Ordinal);
        Assert.Contains("set schema_version to 8", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_seven_is_refused_by_name_with_the_schema_eight_shape()
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 7);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("schema_version 7", error.Message, StringComparison.Ordinal);
        Assert.Contains("schema 8", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_four_is_refused_by_name_with_the_schema_eight_shape()
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 4);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("schema_version 4", error.Message, StringComparison.Ordinal);
        Assert.Contains("schema 8", error.Message, StringComparison.Ordinal);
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
        string directory = WriteConfig(DefaultPhonon, schemaVersion: 9);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("schema_version 9", error.Message, StringComparison.Ordinal);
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
    public void Absolute_data_root_loads_verbatim_without_creating_the_folder()
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("config-store-absolute"), "voices")
            .Replace(Path.DirectorySeparatorChar, '/');
        string directory = WriteConfig(DefaultPhonon, dataRoot: dataRoot);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(dataRoot, config.DataRoot);
        Assert.False(Directory.Exists(dataRoot), $"the loader created the data folder: {dataRoot}");
    }

    [Fact]
    public void Absolute_data_root_with_surrounding_whitespace_loads_trimmed()
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("config-store-absolute-trim"), "voices")
            .Replace(Path.DirectorySeparatorChar, '/');
        string directory = WriteConfig(DefaultPhonon, dataRoot: $"  {dataRoot}  ");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(dataRoot, config.DataRoot);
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
            SentenceGapMs: 250,
            ParagraphGapMs: 750,
            LogLevel: LogLevelSetting.Debug,
            Voices: Array.Empty<VoicePreference>(),
            RememberedVoices: [new RememberedVoice("narrator", "edge", "en-US-AvaNeural")]);

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(config.DataRoot, loaded.DataRoot);
        Assert.Equal(config.EdgeConcurrency, loaded.EdgeConcurrency);
        Assert.Equal(config.PhononCpuThreads, loaded.PhononCpuThreads);
        Assert.Equal(config.PhononGpuRequests, loaded.PhononGpuRequests);
        Assert.Equal(config.PhononDevice, loaded.PhononDevice);
        Assert.Equal(config.OmniVoiceGpuRequests, loaded.OmniVoiceGpuRequests);
        Assert.Equal(config.ExportConcurrency, loaded.ExportConcurrency);
        Assert.Equal(config.ExportBitrateBps, loaded.ExportBitrateBps);
        Assert.Equal(config.ExportCompressionLevel, loaded.ExportCompressionLevel);
        Assert.Equal(config.SentenceGapMs, loaded.SentenceGapMs);
        Assert.Equal(config.ParagraphGapMs, loaded.ParagraphGapMs);
        Assert.Equal(config.Voices, loaded.Voices);
        Assert.Equal(config.RememberedVoices, loaded.RememberedVoices);
        Assert.Equal(LogLevelSetting.Debug, loaded.LogLevel);
        Assert.Equal(
            new RememberedVoice("narrator", "edge", "en-US-AvaNeural"),
            Assert.Single(loaded.RememberedVoices));
        string text = File.ReadAllText(Path.Combine(directory, "config.json"));
        Assert.Contains("\"remembered_voices\": [", text, StringComparison.Ordinal);
        Assert.Contains("\"role\": \"narrator\"", text, StringComparison.Ordinal);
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
    [InlineData("export.sentence_gap_ms", -1)]
    [InlineData("export.sentence_gap_ms", 1001)]
    [InlineData("export.paragraph_gap_ms", -1)]
    [InlineData("export.paragraph_gap_ms", 1001)]
    [InlineData("export.chapter_gap_ms", -1)]
    [InlineData("export.chapter_gap_ms", 10001)]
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
            "export.sentence_gap_ms" => ValidConfig(directory) with { SentenceGapMs = value },
            "export.paragraph_gap_ms" => ValidConfig(directory) with { ParagraphGapMs = value },
            "export.chapter_gap_ms" => ValidConfig(directory) with { ChapterGapMs = value },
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

    [Fact]
    public void Omitted_voices_and_remembered_voices_load_as_empty_lists()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Empty(config.Voices);
        Assert.Empty(config.RememberedVoices);
    }

    [Fact]
    public void Voices_round_trip_and_false_or_empty_values_are_omitted()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-voices");
        AppConfig config = new(
            Path.Combine(directory, "data"),
            EdgeConcurrency: 2,
            PhononCpuThreads: -1,
            PhononGpuRequests: 2,
            PhononDevice: PhononDevice.Cpu,
            OmniVoiceGpuRequests: 2,
            ExportConcurrency: 4,
            ExportBitrateBps: 48_000,
            ExportCompressionLevel: 7,
            SentenceGapMs: 200,
            ParagraphGapMs: 600,
            LogLevel: LogLevelSetting.Error,
            Voices:
            [
                new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: "narration"),
                new VoicePreference("edge", "en-US-GuyNeural", Banned: false, Note: null),
                new VoicePreference("phonon", "voice-7", Banned: false, Note: "whisper"),
            ],
            RememberedVoices: Array.Empty<RememberedVoice>());

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(config.Voices, loaded.Voices);
        string text = File.ReadAllText(Path.Combine(directory, "config.json"));
        Assert.Contains("\"banned\": true", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"banned\": false", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"note\": \"\"", text, StringComparison.Ordinal);
        Assert.Contains("\"note\": \"narration\"", text, StringComparison.Ordinal);
        Assert.Contains("\"note\": \"whisper\"", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[ { "voice_id": "en-US-AvaNeural" } ]""", "voices[0].provider")]
    [InlineData("""[ { "provider": "edge", "voice_id": "" } ]""", "voices[0].voice_id")]
    [InlineData("""[ { "provider": "edge", "voice_id": "x", "banned": "yes" } ]""", "voices[0].banned")]
    [InlineData("""[ { "provider": "edge", "voice_id": "x", "note": 4 } ]""", "voices[0].note")]
    public void An_invalid_voice_record_is_refused_by_field(string voices, string field)
    {
        string directory = WriteConfig(DefaultPhonon, voices: voices);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_from_schema_three_applies_known_fields_and_keeps_invalid_missing_and_data_root()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import");
        AppConfig current = ValidConfig(directory);
        string json =
            """
            {
              "schema_version": 3,
              "data_root": "D:/another-install",
              "edge": { "concurrency": 9 },
              "phonon": { "device": "cuda", "cpu_threads": 4, "gpu_requests": 0 },
              "omnivoice": { "gpu_requests": 1 },
              "export": { "concurrency": 6, "bitrate_bps": 64000, "compression_level": 2 },
              "log": { "level": "info" },
              "mystery": 1
            }
            """;

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(8, imported.Applied);
        Assert.Equal(20, imported.Kept);
        Assert.Equal(3, imported.Ignored);
        Assert.Equal(9, imported.Config.EdgeConcurrency);
        Assert.Equal(4, imported.Config.PhononCpuThreads);
        Assert.Equal(PhononDevice.Cuda, imported.Config.PhononDevice);
        Assert.Equal(2, imported.Config.PhononGpuRequests);
        Assert.Equal(1, imported.Config.OmniVoiceGpuRequests);
        Assert.Equal(6, imported.Config.ExportConcurrency);
        Assert.Equal(64_000, imported.Config.ExportBitrateBps);
        Assert.Equal(2, imported.Config.ExportCompressionLevel);
        Assert.Equal(LogLevelSetting.Info, imported.Config.LogLevel);
        Assert.Equal(current.DataRoot, imported.Config.DataRoot);
        Assert.Equal(current.Voices, imported.Config.Voices);
        Assert.Equal(current.RememberedVoices, imported.Config.RememberedVoices);
    }

    [Fact]
    public void Import_from_schema_five_replaces_voices_and_remembered_voices_and_never_imports_the_data_root()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-voices");
        AppConfig current = ValidConfig(directory);
        string json =
            """
            {
              "schema_version": 5,
              "data_root": "D:/another-install",
              "edge": { "concurrency": 5 },
              "phonon": { "device": "cpu", "cpu_threads": -1, "gpu_requests": 3 },
              "omnivoice": { "gpu_requests": 3 },
              "export": { "concurrency": 5, "bitrate_bps": 96000, "compression_level": 4, "sentence_gap_ms": 150, "paragraph_gap_ms": 0 },
              "log": { "level": "debug" },
              "voices": [
                { "provider": "edge", "voice_id": "en-US-AvaNeural", "banned": true },
                { "provider": "phonon", "voice_id": "voice-7", "note": "whisper" }
              ],
              "remembered_voices": [
                { "role": "narrator", "provider": "edge", "voice_id": "en-US-AvaNeural" },
                { "role": "fallback-male", "provider": "phonon", "voice_id": "voice-7" }
              ]
            }
            """;

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(13, imported.Applied);
        Assert.Equal(15, imported.Kept);
        Assert.Equal(2, imported.Ignored);
        Assert.Equal(current.DataRoot, imported.Config.DataRoot);
        Assert.Equal(150, imported.Config.SentenceGapMs);
        Assert.Equal(0, imported.Config.ParagraphGapMs);
        Assert.Equal(
            [
                new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: null),
                new VoicePreference("phonon", "voice-7", Banned: false, Note: "whisper"),
            ],
            imported.Config.Voices);
        Assert.Equal(
            [
                new RememberedVoice("narrator", "edge", "en-US-AvaNeural"),
                new RememberedVoice("fallback-male", "phonon", "voice-7"),
            ],
            imported.Config.RememberedVoices);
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
        SentenceGapMs: 200,
        ParagraphGapMs: 600,
        LogLevel: LogLevelSetting.Error,
        Voices: Array.Empty<VoicePreference>(),
        RememberedVoices: Array.Empty<RememberedVoice>(),
        ChapterGapMs: 5000);

    private static string WriteConfig(
        string phonon,
        string dataRoot = "C:/stonetext-data",
        int schemaVersion = 8,
        string edge = """{ "concurrency": 2 }""",
        string omniVoice = """{ "gpu_requests": 2 }""",
        string export = """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600 }""",
        string? log = """{ "level": "error" }""",
        string? voices = null,
        string? remembered = null,
        string? llm = null,
        string? stt = null)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store");
        string logSuffix = log is null ? "" : $",\n  \"log\": {log}";
        string voicesSuffix = voices is null ? "" : $",\n  \"voices\": {voices}";
        string rememberedSuffix = remembered is null ? "" : $",\n  \"remembered_voices\": {remembered}";
        string llmSuffix = llm is null ? "" : $",\n  \"llm\": {llm}";
        string sttSuffix = stt is null ? "" : $",\n  \"stt\": {stt}";
        File.WriteAllText(
            Path.Combine(directory, "config.json"),
            $$"""
            {
              "schema_version": {{schemaVersion}},
              "data_root": "{{dataRoot}}",
              "edge": {{edge}},
              "phonon": {{phonon}},
              "omnivoice": {{omniVoice}},
              "export": {{export}}{{logSuffix}}{{voicesSuffix}}{{rememberedSuffix}}{{llmSuffix}}{{sttSuffix}}
            }
            """);
        return directory;
    }
}
