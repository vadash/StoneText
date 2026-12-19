using System.Text.Json;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The current config.json contract: strict launch loading, one full save round trip, field-named
/// rejection without file replacement, and relaxed import that keeps invalid or absent values.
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

    [Fact]
    public void Missing_gaps_load_the_new_conversion_defaults()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(1500, config.ChapterGapMs);
        Assert.Equal(1200, config.HeadingGapMs);
        Assert.Equal(2000, config.SceneBreakGapMs);
        Assert.Equal(180, config.RoleSwitchGapMs);
    }

    [Fact]
    public void Missing_verify_synthesis_loads_flagged()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(VerifySynthesisMode.Flagged, config.VerifySynthesis);
    }

    [Fact]
    public void Missing_export_container_loads_ogg_opus()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal("ogg_opus", config.ExportContainer);
    }

    [Fact]
    public void M4b_export_container_round_trips_through_save_and_load()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-container-roundtrip");

        AppConfig config = ValidConfig(directory) with { ExportContainer = "m4b_aac" };
        ConfigStore.Save(config, directory);

        Assert.Equal("m4b_aac", ConfigStore.Load(directory).ExportContainer);
        Assert.Contains("\"container\": \"m4b_aac\"", File.ReadAllText(Path.Combine(directory, "config.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_export_container_is_rejected_by_field()
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "container": "mp3", "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("export.container", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_applies_a_valid_export_container_and_keeps_the_current_value_for_an_invalid_one()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-container-import");
        AppConfig current = ValidConfig(directory);

        ConfigImport accepted = ConfigStore.Import("""{ "export": { "container": "m4b_aac" } }""", current);
        ConfigImport rejected = ConfigStore.Import("""{ "export": { "container": "mp3" } }""", current);

        Assert.Equal("m4b_aac", accepted.Config.ExportContainer);
        Assert.Equal("ogg_opus", rejected.Config.ExportContainer);
    }

    [Fact]
    public void Verify_synthesis_modes_round_trip_through_save_and_load()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-verify-roundtrip");

        foreach (VerifySynthesisMode mode in Enum.GetValues<VerifySynthesisMode>())
        {
            AppConfig config = ValidConfig(directory) with { VerifySynthesis = mode };
            ConfigStore.Save(config, directory);
            Assert.Equal(mode, ConfigStore.Load(directory).VerifySynthesis);
        }
    }

    [Fact]
    public void An_unknown_verify_synthesis_value_is_rejected_by_field()
    {
        string directory = WriteConfig(DefaultPhonon, verifySynthesis: "\"everything\"");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("verify_synthesis", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_applies_a_valid_verify_synthesis_and_keeps_the_current_value_for_an_invalid_one()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-verify-import");
        AppConfig current = ValidConfig(directory) with { VerifySynthesis = VerifySynthesisMode.Off };

        ConfigImport accepted = ConfigStore.Import("""{ "verify_synthesis": "local" }""", current);
        ConfigImport rejected = ConfigStore.Import("""{ "verify_synthesis": "everything" }""", current);

        Assert.Equal(VerifySynthesisMode.Local, accepted.Config.VerifySynthesis);
        Assert.Equal(VerifySynthesisMode.Off, rejected.Config.VerifySynthesis);
    }

    [Fact]
    public void Out_of_range_role_switch_gap_is_rejected_by_field()
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "role_switch_gap_ms": 1001 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("export.role_switch_gap_ms", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_bitrate_below_twelve_thousand_is_rejected_and_twelve_thousand_loads()
    {
        string rejected = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "bitrate_bps": 11999, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600 }""");
        string accepted = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "bitrate_bps": 12000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600 }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(rejected));
        Assert.Contains(
            "export.bitrate_bps must be an integer between 12000 and 256000",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal(12_000, ConfigStore.Load(accepted).ExportBitrateBps);
    }

    [Fact]
    public void Import_rejects_a_bitrate_below_twelve_thousand_and_keeps_the_current_value()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-bitrate");
        AppConfig current = ValidConfig(directory);

        ConfigImport rejected = ConfigStore.Import("""{ "export": { "bitrate_bps": 11999 } }""", current);
        ConfigImport accepted = ConfigStore.Import("""{ "export": { "bitrate_bps": 12000 } }""", current);

        Assert.Equal(current.ExportBitrateBps, rejected.Config.ExportBitrateBps);
        Assert.Equal(0, rejected.Applied);
        Assert.Equal(12_000, accepted.Config.ExportBitrateBps);
        Assert.Equal(1, accepted.Applied);
    }

    [Fact]
    public void Shipped_sample_loads_with_the_documented_values()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-sample");
        File.Copy(
            Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "config.json"),
            Path.Combine(directory, "config.json"));

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(
            new AppConfig(
                Path.Combine(directory, "data"), 8, -1, 1, PhononDevice.Cpu, 1, 4, 48000, 7, 280, 650,
                LogLevelSetting.Error, Array.Empty<VoicePreference>(), Array.Empty<RememberedVoice>(),
                ChapterGapMs: 1500, HeadingGapMs: 1200, SceneBreakGapMs: 2000, RoleSwitchGapMs: 180,
                VerifySynthesis: VerifySynthesisMode.Flagged),
            config);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"8\"")]
    [InlineData("7")]
    [InlineData("9")]
    public void Schema_is_required_and_must_name_the_current_shape(string? schemaVersion)
    {
        string directory = WriteConfig(DefaultPhonon, schemaVersion: schemaVersion);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("schema_version", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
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
    public void Missing_config_names_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-missing");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
        Assert.Contains("missing", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("[]")]
    public void Malformed_or_non_object_document_names_the_file(string json)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-malformed");
        string path = Path.Combine(directory, "config.json");
        File.WriteAllText(path, json);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(path, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("edge", """{ "concurrency": 2.5 }""", "edge.concurrency")]
    [InlineData("edge", """{ "concurrency": "2" }""", "edge.concurrency")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": 2.5, "gpu_requests": 2 }""", "phonon.cpu_threads")]
    [InlineData("phonon", """{ "device": "cpu", "cpu_threads": "2", "gpu_requests": 2 }""", "phonon.cpu_threads")]
    [InlineData("export", """{ "concurrency": 4, "bitrate_bps": 48000.5, "compression_level": 7 }""", "export.bitrate_bps")]
    [InlineData("export", """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7.5 }""", "export.compression_level")]
    [InlineData("llm", """{ "concurrency": "4", "streaming_enabled": false }""", "llm.concurrency")]
    [InlineData("stt", """{ "batch_size": 4.5 }""", "stt.batch_size")]
    public void Wrong_json_number_or_string_type_is_rejected_by_field(string section, string body, string field)
    {
        string directory = section switch
        {
            "edge" => WriteConfig(DefaultPhonon, edge: body),
            "phonon" => WriteConfig(body),
            "export" => WriteConfig(DefaultPhonon, export: body),
            "llm" => WriteConfig(DefaultPhonon, llm: body),
            _ => WriteConfig(DefaultPhonon, stt: body),
        };

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_or_non_string_data_root_is_rejected_by_field(bool missing)
    {
        string directory = WriteConfig(DefaultPhonon, dataRoot: missing ? null : "C:/stonetext-data");
        string path = Path.Combine(directory, "config.json");
        if (!missing)
        {
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(
                    "\"data_root\": \"C:/stonetext-data\"",
                    "\"data_root\": 4",
                    StringComparison.Ordinal));
        }

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("data_root", error.Message, StringComparison.Ordinal);
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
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
            PhononCpuThreads: 6,
            PhononGpuRequests: 4,
            PhononDevice: PhononDevice.Cuda,
            OmniVoiceGpuRequests: 1,
            ExportConcurrency: 5,
            ExportBitrateBps: 96_000,
            ExportCompressionLevel: 3,
            SentenceGapMs: 250,
            ParagraphGapMs: 750,
            LogLevel: LogLevelSetting.Debug,
            Voices:
            [
                new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: "narration"),
                new VoicePreference("phonon", "voice-7", Banned: false, Note: null),
            ],
            RememberedVoices:
            [
                new RememberedVoice("narrator", "edge", "en-US-AvaNeural"),
                new RememberedVoice("fallback-male", "phonon", "voice-7"),
            ],
            EqualizerEnabled: false,
            DeEsserEnabled: false,
            CompressorEnabled: false,
            SilenceRemovalEnabled: false,
            NormalizeEnabled: false,
            FadeInEnabled: false,
            LlmConcurrency: 7,
            OnlineStreamingEnabled: true,
            ChapterGapMs: 3000,
            RoleSwitchGapMs: 240,
            SttBatchSize: 6,
            SpeakerPauseSplitMs: 900,
            TopSpeakers: 3,
            MinClipsPerSpeaker: 4,
            MaxClipsPerSpeaker: 40,
            HeadingGapMs: 900,
            SceneBreakGapMs: 1800);

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(
            config with { Voices = loaded.Voices, RememberedVoices = loaded.RememberedVoices },
            loaded);
        Assert.Equal(config.Voices, loaded.Voices);
        Assert.Equal(config.RememberedVoices, loaded.RememberedVoices);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "config.json")));
        JsonElement secondVoice = document.RootElement.GetProperty("voices")[1];
        Assert.False(secondVoice.TryGetProperty("banned", out _));
        Assert.False(secondVoice.TryGetProperty("note", out _));
    }

    public static TheoryData<string, Func<AppConfig, AppConfig>> InvalidConfigurations => new()
    {
        { "data_root", config => config with { DataRoot = "relative" } },
        { "edge.concurrency", config => config with { EdgeConcurrency = 0 } },
        { "edge.concurrency", config => config with { EdgeConcurrency = 17 } },
        { "phonon.cpu_threads", config => config with { PhononCpuThreads = 0 } },
        { "phonon.cpu_threads", config => config with { PhononCpuThreads = -2 } },
        { "phonon.gpu_requests", config => config with { PhononGpuRequests = 0 } },
        { "phonon.gpu_requests", config => config with { PhononGpuRequests = 5 } },
        { "omnivoice.gpu_requests", config => config with { OmniVoiceGpuRequests = 0 } },
        { "omnivoice.gpu_requests", config => config with { OmniVoiceGpuRequests = 5 } },
        { "export.concurrency", config => config with { ExportConcurrency = 0 } },
        { "export.concurrency", config => config with { ExportConcurrency = 17 } },
        { "export.bitrate_bps", config => config with { ExportBitrateBps = 499 } },
        { "export.bitrate_bps", config => config with { ExportBitrateBps = 11_999 } },
        { "export.bitrate_bps", config => config with { ExportBitrateBps = 256_001 } },
        { "export.compression_level", config => config with { ExportCompressionLevel = -1 } },
        { "export.compression_level", config => config with { ExportCompressionLevel = 11 } },
        { "export.sentence_gap_ms", config => config with { SentenceGapMs = -1 } },
        { "export.sentence_gap_ms", config => config with { SentenceGapMs = 1001 } },
        { "export.paragraph_gap_ms", config => config with { ParagraphGapMs = -1 } },
        { "export.paragraph_gap_ms", config => config with { ParagraphGapMs = 1001 } },
        { "voices[0].provider", config => config with { Voices = [new VoicePreference("", "voice", Banned: false, Note: null)] } },
        { "remembered_voices[0].role", config => config with { RememberedVoices = [new("character", "edge", "voice")] } },
        { "llm.concurrency", config => config with { LlmConcurrency = 0 } },
        { "llm.concurrency", config => config with { LlmConcurrency = 9 } },
        { "export.chapter_gap_ms", config => config with { ChapterGapMs = -1 } },
        { "export.chapter_gap_ms", config => config with { ChapterGapMs = 10_001 } },
        { "export.heading_gap_ms", config => config with { HeadingGapMs = -1 } },
        { "export.heading_gap_ms", config => config with { HeadingGapMs = 10_001 } },
        { "export.scene_break_gap_ms", config => config with { SceneBreakGapMs = -1 } },
        { "export.scene_break_gap_ms", config => config with { SceneBreakGapMs = 10_001 } },
        { "export.role_switch_gap_ms", config => config with { RoleSwitchGapMs = -1 } },
        { "export.role_switch_gap_ms", config => config with { RoleSwitchGapMs = 1001 } },
        { "stt.batch_size", config => config with { SttBatchSize = 0 } },
        { "stt.batch_size", config => config with { SttBatchSize = 9 } },
        { "stt.pause_split_ms", config => config with { SpeakerPauseSplitMs = 299 } },
        { "stt.pause_split_ms", config => config with { SpeakerPauseSplitMs = 1501 } },
        { "stt.top_speakers", config => config with { TopSpeakers = 0 } },
        { "stt.top_speakers", config => config with { TopSpeakers = 21 } },
        { "stt.min_clips_per_speaker", config => config with { MinClipsPerSpeaker = 0 } },
        { "stt.min_clips_per_speaker", config => config with { MinClipsPerSpeaker = 51 } },
        { "stt.max_clips_per_speaker", config => config with { MaxClipsPerSpeaker = 0 } },
        { "stt.max_clips_per_speaker", config => config with { MaxClipsPerSpeaker = 201 } },
    };

    [Theory]
    [MemberData(nameof(InvalidConfigurations))]
    public void Save_refuses_an_invalid_field_by_name_without_touching_the_file(
        string field,
        Func<AppConfig, AppConfig> invalidate)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-save-range");
        ConfigStore.Save(ValidConfig(directory), directory);
        string path = Path.Combine(directory, "config.json");
        byte[] before = File.ReadAllBytes(path);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(
            () => ConfigStore.Save(invalidate(ValidConfig(directory)), directory));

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
    public void Import_merges_one_mixed_document_and_keeps_invalid_values()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import");
        AppConfig current = ValidConfig(directory) with
        {
            Voices = [new VoicePreference("edge", "old-voice", Banned: false, Note: "old")],
            RememberedVoices = [new RememberedVoice("unknown-speaker", "edge", "old-voice")],
        };
        const string json =
            """
            {
              "schema_version": 3,
              "data_root": "D:/another-install",
              "edge": { "concurrency": 9 },
              "phonon": { "device": "cuda", "cpu_threads": 4, "gpu_requests": 0 },
              "omnivoice": { "gpu_requests": 1 },
              "export": {
                "concurrency": 6, "bitrate_bps": 0, "compression_level": 2,
                "sentence_gap_ms": 100, "paragraph_gap_ms": 0, "chapter_gap_ms": 2500,
                "heading_gap_ms": 900, "scene_break_gap_ms": 1800, "role_switch_gap_ms": 210,
                "equalizer_enabled": false, "deesser_enabled": true, "compressor_enabled": false,
                "silence_removal_enabled": false, "normalize_enabled": true, "fade_in_enabled": false
              },
              "log": { "level": "info" },
              "voices": [ { "provider": "edge", "voice_id": "en-US-AvaNeural", "banned": true, "note": "narration" } ],
              "remembered_voices": [
                { "role": "narrator", "provider": "edge", "voice_id": "en-US-AvaNeural" },
                { "role": "fallback-male", "provider": "phonon", "voice_id": "voice-7" }
              ],
              "llm": { "concurrency": 2, "streaming_enabled": true },
              "stt": { "batch_size": 6, "pause_split_ms": 900, "top_speakers": 3, "min_clips_per_speaker": 4, "max_clips_per_speaker": 40 },
              "verify_synthesis": "local",
              "mystery": 1
            }
            """;

        ConfigImport imported = ConfigStore.Import(json, current);
        AppConfig expected = current with
        {
            EdgeConcurrency = 9,
            PhononCpuThreads = 4,
            PhononDevice = PhononDevice.Cuda,
            OmniVoiceGpuRequests = 1,
            ExportConcurrency = 6,
            ExportCompressionLevel = 2,
            SentenceGapMs = 100,
            ParagraphGapMs = 0,
            ChapterGapMs = 2500,
            HeadingGapMs = 900,
            SceneBreakGapMs = 1800,
            RoleSwitchGapMs = 210,
            LogLevel = LogLevelSetting.Info,
            Voices = [new VoicePreference("edge", "en-US-AvaNeural", Banned: true, Note: "narration")],
            RememberedVoices =
            [
                new RememberedVoice("narrator", "edge", "en-US-AvaNeural"),
                new RememberedVoice("fallback-male", "phonon", "voice-7"),
            ],
            EqualizerEnabled = false,
            DeEsserEnabled = true,
            CompressorEnabled = false,
            SilenceRemovalEnabled = false,
            NormalizeEnabled = true,
            FadeInEnabled = false,
            LlmConcurrency = 2,
            OnlineStreamingEnabled = true,
            SttBatchSize = 6,
            SpeakerPauseSplitMs = 900,
            TopSpeakers = 3,
            MinClipsPerSpeaker = 4,
            MaxClipsPerSpeaker = 40,
            VerifySynthesis = VerifySynthesisMode.Local,
        };

        Assert.Equal(29, imported.Applied);
        Assert.True(imported.Kept >= 2);
        Assert.Equal(3, imported.Ignored);
        Assert.Equal(
            expected with { Voices = imported.Config.Voices, RememberedVoices = imported.Config.RememberedVoices },
            imported.Config);
        Assert.Equal(expected.Voices, imported.Config.Voices);
        Assert.Equal(expected.RememberedVoices, imported.Config.RememberedVoices);
    }

    [Fact]
    public void Import_keeps_the_current_voice_arrays_when_entries_are_invalid()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-bad-arrays");
        AppConfig current = ValidConfig(directory) with
        {
            Voices = [new VoicePreference("edge", "old-voice", Banned: true, Note: null)],
            RememberedVoices = [new RememberedVoice("narrator", "edge", "old-voice")],
        };
        const string json =
            """
            {
              "voices": [ { "provider": "edge" } ],
              "remembered_voices": [ { "role": "character", "provider": "edge", "voice_id": "x" } ]
            }
            """;

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(0, imported.Applied);
        Assert.True(imported.Kept > 0);
        Assert.Equal(0, imported.Ignored);
        Assert.Equal(current.Voices, imported.Config.Voices);
        Assert.Equal(current.RememberedVoices, imported.Config.RememberedVoices);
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
        string? dataRoot = "C:/stonetext-data",
        string? schemaVersion = "8",
        string edge = """{ "concurrency": 2 }""",
        string omniVoice = """{ "gpu_requests": 2 }""",
        string export = """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600 }""",
        string? log = """{ "level": "error" }""",
        string? voices = null,
        string? remembered = null,
        string? llm = null,
        string? stt = null,
        string? verifySynthesis = null)
    {
        string directory = WorkPaths.NewCaseDirectory("config-store");
        string schema = schemaVersion is null ? "" : $"\"schema_version\": {schemaVersion},";
        string root = dataRoot is null ? "" : $"\"data_root\": \"{dataRoot}\",";
        string logSuffix = log is null ? "" : $",\n  \"log\": {log}";
        string voicesSuffix = voices is null ? "" : $",\n  \"voices\": {voices}";
        string rememberedSuffix = remembered is null ? "" : $",\n  \"remembered_voices\": {remembered}";
        string llmSuffix = llm is null ? "" : $",\n  \"llm\": {llm}";
        string sttSuffix = stt is null ? "" : $",\n  \"stt\": {stt}";
        string verifySuffix = verifySynthesis is null ? "" : $",\n  \"verify_synthesis\": {verifySynthesis}";
        File.WriteAllText(
            Path.Combine(directory, "config.json"),
            $$"""
            {
              {{schema}}
              {{root}}
              "edge": {{edge}},
              "phonon": {{phonon}},
              "omnivoice": {{omniVoice}},
              "export": {{export}}{{logSuffix}}{{voicesSuffix}}{{rememberedSuffix}}{{llmSuffix}}{{sttSuffix}}{{verifySuffix}}
            }
            """);
        return directory;
    }
}
