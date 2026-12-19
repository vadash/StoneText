using System.Text;
using System.Text.Json;
using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>
/// Loads, validates, and saves the executable-adjacent <c>config.json</c>. Missing or malformed JSON,
/// unknown schema, a relative root, and out-of-range values are rejected by field name with the
/// full config path in every message; there is no fallback, no AppData path, and no hidden default,
/// so edits apply only after a restart. Older schemas are refused by name; schema 5 names the
/// one-line edit that moves it to this build's schema 8, and every other version names schema 8 and
/// the shape. There is no migration. The one default is the portable one: an empty
/// <c>data_root</c> means the <c>data</c> folder beside the executable. The optional
/// <c>voices</c> array carries per-voice preferences that outlive the catalog and are only read by
/// casting; false and empty values are omitted from the written form. The optional
/// <c>remembered_voices</c> array carries one manual voice per static role: a fresh import
/// pre-fills the ever-present roles (and the System row when one exists) from it, and a
/// successful analysis applies it as a
/// manual assignment.
/// </summary>
public static partial class ConfigStore
{
    private const int SchemaVersion = 8;

    internal static string PathFor(string appDirectory) => Path.Combine(appDirectory, "config.json");

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private static readonly IReadOnlyList<VoicePreference> NoVoices = Array.Empty<VoicePreference>();

    private static readonly HashSet<string> ImportedKeys = new(StringComparer.Ordinal)
    {
        "edge",
        "phonon",
        "omnivoice",
        "export",
        "log",
        "voices",
        "remembered_voices",
        "llm",
        "stt",
        "verify_synthesis",
    };

    private const string SchemaEightShape =
        """{ "schema_version": 8, "data_root": "", "edge": { "concurrency": 8 }, "phonon": { "device": "cpu", "cpu_threads": -1, "gpu_requests": 1 }, "omnivoice": { "gpu_requests": 1 }, "export": { "concurrency": 4, "container": "ogg_opus", "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 280, "paragraph_gap_ms": 650, "chapter_gap_ms": 1500, "heading_gap_ms": 1200, "scene_break_gap_ms": 2000, "role_switch_gap_ms": 180 }, "log": { "level": "error" }, "voices": [], "remembered_voices": [], "llm": { "concurrency": 4, "streaming_enabled": false }, "stt": { "batch_size": 4, "pause_split_ms": 800, "top_speakers": 5, "min_clips_per_speaker": 5, "max_clips_per_speaker": 50 }, "verify_synthesis": "flagged" }""";

    public static AppConfig Load(string appDirectory)
    {
        string path = Path.Combine(appDirectory, "config.json");
        if (!File.Exists(path))
            throw new BootstrapFailedException($"Configuration file is missing: {path}");

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException($"Configuration file could not be read: {path} ({ex.Message})");
        }

        return Parse(json, path, appDirectory);
    }

    /// <summary>
    /// Writes the record as the schema-8 document beside the executable. The document runs through
    /// <see cref="Parse"/> before the file is touched, so a rejected value never replaces the
    /// previous bytes. A write failure surfaces as a configuration error with the file untouched.
    /// </summary>
    public static void Save(AppConfig config, string appDirectory)
    {
        string path = PathFor(appDirectory);
        string json = Serialize(config);
        Parse(json, path, appDirectory);

        try
        {
            AtomicFile.WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(json + "\n"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException(
                $"{path}: the configuration file could not be written ({ex.Message})");
        }
    }

    /// <summary>
    /// The relaxed reader used by the Settings import: the schema version is ignored, every known
    /// field is read through the same strict readers <see cref="Parse"/> uses, and a missing or
    /// invalid field keeps the current value. Unknown keys and <c>data_root</c> are ignored; a
    /// present, valid <c>voices</c> or <c>remembered_voices</c> array replaces the current one. The counts describe exactly
    /// what the user gained, kept, and ignored, and the merged record still has to pass the strict
    /// validator before it is written.
    /// </summary>
    public static ConfigImport Import(string json, AppConfig current)
    {
        const string path = "The imported configuration";
        using JsonDocument document = ReadDocument(json, path);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path} must contain a JSON object.");

        int applied = 0;
        int kept = 0;
        int ignored = 0;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!ImportedKeys.Contains(property.Name))
                ignored++;
        }

        int edgeConcurrency = Read(
            () => RequireInteger(root, path, "edge", "concurrency", 1, 16),
            current.EdgeConcurrency,
            ref applied,
            ref kept);
        int phononCpuThreads = Read(
            () => RequireCpuThreads(root, path),
            current.PhononCpuThreads,
            ref applied,
            ref kept);
        int phononGpuRequests = Read(
            () => RequireInteger(root, path, "phonon", "gpu_requests", 1, 4),
            current.PhononGpuRequests,
            ref applied,
            ref kept);
        PhononDevice phononDevice = Read(
            () => RequirePhononDevice(root, path),
            current.PhononDevice,
            ref applied,
            ref kept);
        int omniVoiceGpuRequests = Read(
            () => RequireInteger(root, path, "omnivoice", "gpu_requests", 1, 4),
            current.OmniVoiceGpuRequests,
            ref applied,
            ref kept);
        int exportConcurrency = Read(
            () => RequireInteger(root, path, "export", "concurrency", 1, 16),
            current.ExportConcurrency,
            ref applied,
            ref kept);
        int bitrate = Read(
            () => RequireInteger(root, path, "export", "bitrate_bps", 12_000, 256_000),
            current.ExportBitrateBps,
            ref applied,
            ref kept);
        int compression = Read(
            () => RequireInteger(root, path, "export", "compression_level", 0, 10),
            current.ExportCompressionLevel,
            ref applied,
            ref kept);
        int sentenceGapMs = Read(
            () => RequireInteger(root, path, "export", "sentence_gap_ms", 0, 1000),
            current.SentenceGapMs,
            ref applied,
            ref kept);
        int paragraphGapMs = Read(
            () => RequireInteger(root, path, "export", "paragraph_gap_ms", 0, 1000),
            current.ParagraphGapMs,
            ref applied,
            ref kept);
        int chapterGapMs = Read(
            () => RequireInteger(root, path, "export", "chapter_gap_ms", 0, 10000),
            current.ChapterGapMs,
            ref applied,
            ref kept);
        int headingGapMs = Read(
            () => RequireInteger(root, path, "export", "heading_gap_ms", 0, 10000),
            current.HeadingGapMs,
            ref applied,
            ref kept);
        int sceneBreakGapMs = Read(
            () => RequireInteger(root, path, "export", "scene_break_gap_ms", 0, 10000),
            current.SceneBreakGapMs,
            ref applied,
            ref kept);
        int roleSwitchGapMs = Read(
            () => RequireInteger(root, path, "export", "role_switch_gap_ms", 0, 1000),
            current.RoleSwitchGapMs,
            ref applied,
            ref kept);
        LogLevelSetting logLevel = Read(
            () => RequireLogLevel(root, path),
            current.LogLevel,
            ref applied,
            ref kept);
        IReadOnlyList<VoicePreference> voices = root.TryGetProperty("voices", out _)
            ? Read(() => RequireVoices(root, path), current.Voices, ref applied, ref kept)
            : Keep(current.Voices, ref kept);
        IReadOnlyList<RememberedVoice> rememberedVoices = root.TryGetProperty("remembered_voices", out _)
            ? Read(() => RequireRememberedVoices(root, path), current.RememberedVoices, ref applied, ref kept)
            : Keep(current.RememberedVoices, ref kept);
        bool equalizerEnabled = Read(
            () => RequireChainFlag(root, path, "equalizer_enabled"),
            current.EqualizerEnabled,
            ref applied,
            ref kept);
        bool deEsserEnabled = Read(
            () => RequireChainFlag(root, path, "deesser_enabled"),
            current.DeEsserEnabled,
            ref applied,
            ref kept);
        bool compressorEnabled = Read(
            () => RequireChainFlag(root, path, "compressor_enabled"),
            current.CompressorEnabled,
            ref applied,
            ref kept);
        bool silenceRemovalEnabled = Read(
            () => RequireChainFlag(root, path, "silence_removal_enabled"),
            current.SilenceRemovalEnabled,
            ref applied,
            ref kept);
        bool normalizeEnabled = Read(
            () => RequireChainFlag(root, path, "normalize_enabled"),
            current.NormalizeEnabled,
            ref applied,
            ref kept);
        bool fadeInEnabled = Read(
            () => RequireChainFlag(root, path, "fade_in_enabled"),
            current.FadeInEnabled,
            ref applied,
            ref kept);
        int llmConcurrency = Read(
            () => RequireInteger(root, path, "llm", "concurrency", 1, 8),
            current.LlmConcurrency,
            ref applied,
            ref kept);
        bool onlineStreamingEnabled = Read(
            () => RequireLlmFlag(root, path, "streaming_enabled"),
            current.OnlineStreamingEnabled,
            ref applied,
            ref kept);
        int sttBatchSize = Read(
            () => RequireSttInteger(root, path, "batch_size", 1, 8),
            current.SttBatchSize,
            ref applied,
            ref kept);
        int speakerPauseSplitMs = Read(
            () => RequireSttInteger(root, path, "pause_split_ms", 300, 1500),
            current.SpeakerPauseSplitMs,
            ref applied,
            ref kept);
        int topSpeakers = Read(
            () => RequireSttInteger(root, path, "top_speakers", 1, 20),
            current.TopSpeakers,
            ref applied,
            ref kept);
        int minClipsPerSpeaker = Read(
            () => RequireSttInteger(root, path, "min_clips_per_speaker", 1, 50),
            current.MinClipsPerSpeaker,
            ref applied,
            ref kept);
        int maxClipsPerSpeaker = Read(
            () => RequireSttInteger(root, path, "max_clips_per_speaker", 1, 200),
            current.MaxClipsPerSpeaker,
            ref applied,
            ref kept);
        VerifySynthesisMode verifySynthesis = Read(
            () => RequireVerifySynthesis(root, path),
            current.VerifySynthesis,
            ref applied,
            ref kept);
        string exportContainer = Read(
            () => RequireExportContainer(root, path),
            current.ExportContainer,
            ref applied,
            ref kept);

        return new ConfigImport(
            new AppConfig(
                current.DataRoot,
                edgeConcurrency,
                phononCpuThreads,
                phononGpuRequests,
                phononDevice,
                omniVoiceGpuRequests,
                exportConcurrency,
                bitrate,
                compression,
                sentenceGapMs,
                paragraphGapMs,
                logLevel,
                voices,
                rememberedVoices,
                equalizerEnabled,
                deEsserEnabled,
                compressorEnabled,
                silenceRemovalEnabled,
                normalizeEnabled,
                fadeInEnabled,
                llmConcurrency,
                onlineStreamingEnabled,
                chapterGapMs,
                sttBatchSize,
                speakerPauseSplitMs,
                topSpeakers,
                minClipsPerSpeaker,
                maxClipsPerSpeaker,
                headingGapMs,
                sceneBreakGapMs,
                roleSwitchGapMs,
                verifySynthesis,
                exportContainer),
            applied,
            kept,
            ignored);
    }

    internal static string Serialize(AppConfig config)
    {
        var document = new Dictionary<string, object?>
        {
            ["schema_version"] = SchemaVersion,
            ["data_root"] = config.DataRoot,
            ["edge"] = new { concurrency = config.EdgeConcurrency },
            ["phonon"] = new
            {
                device = config.PhononDevice == PhononDevice.Cuda ? "cuda" : "cpu",
                cpu_threads = config.PhononCpuThreads,
                gpu_requests = config.PhononGpuRequests,
            },
            ["omnivoice"] = new { gpu_requests = config.OmniVoiceGpuRequests },
            ["export"] = new Dictionary<string, object?>
            {
                ["concurrency"] = config.ExportConcurrency,
                ["container"] = config.ExportContainer,
                ["bitrate_bps"] = config.ExportBitrateBps,
                ["compression_level"] = config.ExportCompressionLevel,
                ["sentence_gap_ms"] = config.SentenceGapMs,
                ["paragraph_gap_ms"] = config.ParagraphGapMs,
                ["chapter_gap_ms"] = config.ChapterGapMs,
                ["heading_gap_ms"] = config.HeadingGapMs,
                ["scene_break_gap_ms"] = config.SceneBreakGapMs,
                ["role_switch_gap_ms"] = config.RoleSwitchGapMs,
                ["equalizer_enabled"] = config.EqualizerEnabled,
                ["deesser_enabled"] = config.DeEsserEnabled,
                ["compressor_enabled"] = config.CompressorEnabled,
                ["silence_removal_enabled"] = config.SilenceRemovalEnabled,
                ["normalize_enabled"] = config.NormalizeEnabled,
                ["fade_in_enabled"] = config.FadeInEnabled,
            },
            ["log"] = new { level = LogLevelName(config.LogLevel) },
            ["llm"] = new
            {
                concurrency = config.LlmConcurrency,
                streaming_enabled = config.OnlineStreamingEnabled,
            },
            ["stt"] = new
            {
                batch_size = config.SttBatchSize,
                pause_split_ms = config.SpeakerPauseSplitMs,
                top_speakers = config.TopSpeakers,
                min_clips_per_speaker = config.MinClipsPerSpeaker,
                max_clips_per_speaker = config.MaxClipsPerSpeaker,
            },
            ["verify_synthesis"] = VerifySynthesisModeNames.Name(config.VerifySynthesis),
        };
        if (config.Voices.Count > 0)
            document["voices"] = VoiceDocuments(config.Voices);
        if (config.RememberedVoices.Count > 0)
            document["remembered_voices"] = RememberedVoiceDocuments(config.RememberedVoices);
        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    private static object[] VoiceDocuments(IReadOnlyList<VoicePreference> voices)
    {
        var records = new object[voices.Count];
        for (int i = 0; i < voices.Count; i++)
        {
            VoicePreference voice = voices[i];
            var record = new Dictionary<string, object>
            {
                ["provider"] = voice.Provider,
                ["voice_id"] = voice.VoiceId,
            };
            if (voice.Banned)
                record["banned"] = true;
            if (!string.IsNullOrWhiteSpace(voice.Note))
                record["note"] = voice.Note;
            records[i] = record;
        }
        return records;
    }

    private static string LogLevelName(LogLevelSetting level) => level switch
    {
        LogLevelSetting.Error => "error",
        LogLevelSetting.Warning => "warning",
        LogLevelSetting.Info => "info",
        LogLevelSetting.Debug => "debug",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "log.level is not a supported level."),
    };

    private static AppConfig Parse(string json, string path, string appDirectory)
    {
        using JsonDocument document = ReadDocument(json, path);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"Configuration file must contain a JSON object: {path}");

        RequireSchemaVersion(root, path);
        string dataRoot = RequireDataRoot(root, path, appDirectory);
        return new AppConfig(
            dataRoot,
            RequireInteger(root, path, "edge", "concurrency", 1, 16),
            RequireCpuThreads(root, path),
            RequireInteger(root, path, "phonon", "gpu_requests", 1, 4),
            RequirePhononDevice(root, path),
            RequireInteger(root, path, "omnivoice", "gpu_requests", 1, 4),
            RequireInteger(root, path, "export", "concurrency", 1, 16),
            RequireInteger(root, path, "export", "bitrate_bps", 12_000, 256_000),
            RequireInteger(root, path, "export", "compression_level", 0, 10),
            RequireInteger(root, path, "export", "sentence_gap_ms", 0, 1000),
            RequireInteger(root, path, "export", "paragraph_gap_ms", 0, 1000),
            RequireLogLevel(root, path),
            RequireVoices(root, path),
            RequireRememberedVoices(root, path),
            OptionalChainFlag(root, path, "equalizer_enabled"),
            OptionalChainFlag(root, path, "deesser_enabled"),
            OptionalChainFlag(root, path, "compressor_enabled"),
            OptionalChainFlag(root, path, "silence_removal_enabled"),
            OptionalChainFlag(root, path, "normalize_enabled"),
            OptionalChainFlag(root, path, "fade_in_enabled"),
            OptionalLlmConcurrency(root, path),
            OptionalLlmFlag(root, path, "streaming_enabled", false),
            OptionalExportGapMs(root, path, "chapter_gap_ms", 1500, 10000),
            OptionalSttInteger(root, path, "batch_size", 4, 1, 8),
            OptionalSttInteger(root, path, "pause_split_ms", 800, 300, 1500),
            OptionalSttInteger(root, path, "top_speakers", 5, 1, 20),
            OptionalSttInteger(root, path, "min_clips_per_speaker", 5, 1, 50),
            OptionalSttInteger(root, path, "max_clips_per_speaker", 50, 1, 200),
            OptionalExportGapMs(root, path, "heading_gap_ms", 1200, 10000),
            OptionalExportGapMs(root, path, "scene_break_gap_ms", 2000, 10000),
            OptionalExportGapMs(root, path, "role_switch_gap_ms", 180, 1000),
            OptionalVerifySynthesis(root, path),
            OptionalExportContainer(root, path));
    }

    private static string OptionalExportContainer(JsonElement root, string path)
    {
        JsonElement section = Section(root, path, "export");
        if (!section.TryGetProperty("container", out JsonElement value))
            return "ogg_opus";
        return ExportContainerValue(value, path);
    }

    private static string RequireExportContainer(JsonElement root, string path)
    {
        JsonElement section = Section(root, path, "export");
        if (!section.TryGetProperty("container", out JsonElement value))
            throw new BootstrapFailedException($"{path}: export.container is missing and keeps the current value.");
        return ExportContainerValue(value, path);
    }

    private static string ExportContainerValue(JsonElement value, string path)
    {
        string? raw = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (raw is not ("ogg_opus" or "m4b_aac"))
        {
            string shown = raw ?? value.GetRawText();
            throw new BootstrapFailedException(
                $"{path}: export.container must be 'ogg_opus' or 'm4b_aac', not '{shown}'.");
        }
        return raw;
    }
    private static VerifySynthesisMode OptionalVerifySynthesis(JsonElement root, string path)
    {
        if (!root.TryGetProperty("verify_synthesis", out JsonElement value))
            return VerifySynthesisMode.Flagged;
        return VerifySynthesisValue(value, path);
    }

    private static VerifySynthesisMode RequireVerifySynthesis(JsonElement root, string path)
    {
        if (!root.TryGetProperty("verify_synthesis", out JsonElement value))
            throw new BootstrapFailedException($"{path}: verify_synthesis is missing and keeps the current value.");
        return VerifySynthesisValue(value, path);
    }

    private static VerifySynthesisMode VerifySynthesisValue(JsonElement value, string path)
    {
        string? raw = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (!VerifySynthesisModeNames.TryParse(raw, out VerifySynthesisMode mode))
        {
            string shown = raw ?? value.GetRawText();
            throw new BootstrapFailedException(
                $"{path}: verify_synthesis must be 'off', 'flagged', or 'local', not '{shown}'.");
        }
        return mode;
    }

    private static int OptionalLlmConcurrency(JsonElement root, string path)
    {
        if (!root.TryGetProperty("llm", out JsonElement section))
            return 4;
        if (section.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path}: section 'llm' must be an object.");
        if (!section.TryGetProperty("concurrency", out JsonElement value))
            return 4;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number) || number < 1 || number > 8)
            throw new BootstrapFailedException($"{path}: llm.concurrency must be an integer between 1 and 8.");
        return number;
    }

    private static bool RequireLlmFlag(JsonElement root, string path, string field)
    {
        JsonElement section = Section(root, path, "llm");
        if (!section.TryGetProperty(field, out JsonElement value))
            throw new BootstrapFailedException($"{path}: llm.{field} is missing and keeps the current value.");
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BootstrapFailedException($"{path}: llm.{field} must be true or false.");
        return value.GetBoolean();
    }

    private static bool OptionalLlmFlag(JsonElement root, string path, string field, bool fallback)
    {
        if (!root.TryGetProperty("llm", out JsonElement section))
            return fallback;
        if (section.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path}: section 'llm' must be an object.");
        if (!section.TryGetProperty(field, out JsonElement value))
            return fallback;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BootstrapFailedException($"{path}: llm.{field} must be true or false.");
        return value.GetBoolean();
    }

    private static bool OptionalChainFlag(JsonElement root, string path, string field)
    {
        JsonElement section = Section(root, path, "export");
        if (!section.TryGetProperty(field, out JsonElement value))
            return true;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BootstrapFailedException($"{path}: export.{field} must be true or false.");
        return value.GetBoolean();
    }

    private static bool RequireChainFlag(JsonElement root, string path, string field)
    {
        JsonElement section = Section(root, path, "export");
        if (!section.TryGetProperty(field, out JsonElement value))
            throw new BootstrapFailedException($"{path}: export.{field} is missing and keeps the current value.");
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BootstrapFailedException($"{path}: export.{field} must be true or false.");
        return value.GetBoolean();
    }

    private static int OptionalExportGapMs(
        JsonElement root, string path, string field, int fallback, int maximum)
    {
        JsonElement section = Section(root, path, "export");
        if (!section.TryGetProperty(field, out JsonElement value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int number)
            || number < 0
            || number > maximum)
        {
            throw new BootstrapFailedException(
                $"{path}: export.{field} must be an integer between 0 and {maximum}.");
        }
        return number;
    }

    private static int OptionalSttInteger(
        JsonElement root, string path, string field, int fallback, int minimum, int maximum)
    {
        if (!root.TryGetProperty("stt", out JsonElement section))
            return fallback;
        if (section.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path}: section 'stt' must be an object.");
        if (!section.TryGetProperty(field, out JsonElement value))
            return fallback;
        return SttInteger(value, path, field, minimum, maximum);
    }

    private static int RequireSttInteger(
        JsonElement root, string path, string field, int minimum, int maximum)
    {
        JsonElement section = Section(root, path, "stt");
        if (!section.TryGetProperty(field, out JsonElement value))
            throw new BootstrapFailedException(
                $"{path}: stt.{field} is missing and keeps the current value.");
        return SttInteger(value, path, field, minimum, maximum);
    }

    private static int SttInteger(JsonElement value, string path, string field, int minimum, int maximum)
    {
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int number)
            || number < minimum
            || number > maximum)
        {
            throw new BootstrapFailedException(
                $"{path}: stt.{field} must be an integer between {minimum} and {maximum}.");
        }
        return number;
    }

    private static JsonDocument ReadDocument(string json, string path)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException ex)
        {
            throw new BootstrapFailedException($"Configuration file is not valid JSON: {path} ({ex.Message})");
        }
    }

    private static T Read<T>(Func<T> reader, T current, ref int applied, ref int kept)
    {
        try
        {
            T value = reader();
            applied++;
            return value;
        }
        catch (BootstrapFailedException)
        {
            kept++;
            return current;
        }
    }

    private static T Keep<T>(T current, ref int kept)
    {
        kept++;
        return current;
    }

    private static void RequireSchemaVersion(JsonElement root, string path)
    {
        if (!root.TryGetProperty("schema_version", out JsonElement value))
            throw new BootstrapFailedException($"{path}: schema_version is required.");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version))
            throw new BootstrapFailedException($"{path}: schema_version must be an integer, not {value.GetRawText()}.");
        if (version == 5)
            throw new BootstrapFailedException(
                $"{path}: schema 5 is not migrated; set schema_version to 8: {SchemaEightShape}");
        if (version != SchemaVersion)
            throw new BootstrapFailedException(
                $"{path}: schema_version {version} is not supported; this build reads schema {SchemaVersion}: {SchemaEightShape}");
    }

    private static IReadOnlyList<VoicePreference> RequireVoices(JsonElement root, string path)
    {
        if (!root.TryGetProperty("voices", out JsonElement value))
            return NoVoices;
        if (value.ValueKind != JsonValueKind.Array)
            throw new BootstrapFailedException($"{path}: voices must be an array of voice records.");

        var voices = new List<VoicePreference>();
        int index = 0;
        foreach (JsonElement entry in value.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new BootstrapFailedException($"{path}: voices[{index}] must be an object.");
            string provider = RequireVoiceText(entry, path, index, "provider");
            string voiceId = RequireVoiceText(entry, path, index, "voice_id");
            bool banned = false;
            if (entry.TryGetProperty("banned", out JsonElement bannedValue))
            {
                if (bannedValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new BootstrapFailedException($"{path}: voices[{index}].banned must be true or false.");
                banned = bannedValue.GetBoolean();
            }

            string? note = null;
            if (entry.TryGetProperty("note", out JsonElement noteValue))
            {
                if (noteValue.ValueKind != JsonValueKind.String)
                    throw new BootstrapFailedException($"{path}: voices[{index}].note must be a string.");
                string raw = noteValue.GetString() ?? "";
                note = string.IsNullOrWhiteSpace(raw) ? null : raw;
            }

            voices.Add(new VoicePreference(provider, voiceId, banned, note));
            index++;
        }
        return voices;
    }

    private static string RequireVoiceText(JsonElement entry, string path, int index, string field)
    {
        if (!entry.TryGetProperty(field, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new BootstrapFailedException(
                $"{path}: voices[{index}].{field} must be a non-empty string.");
        }
        return value.GetString()!;
    }

    private static string RequireDataRoot(JsonElement root, string path, string appDirectory)
    {
        if (!root.TryGetProperty("data_root", out JsonElement value) || value.ValueKind != JsonValueKind.String)
            throw FailDataRoot(path);

        string? raw = value.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return PortableDataRoot(path, appDirectory);

        string dataRoot = raw.Trim();
        if (!Path.IsPathFullyQualified(dataRoot))
            throw new BootstrapFailedException(
                $"{path}: data_root must be an absolute path, or empty to use the data folder beside the application.");
        return dataRoot;

        static BootstrapFailedException FailDataRoot(string path) =>
            new($"{path}: data_root is not set. Use an empty string for the portable data folder, or an absolute folder.");
    }

    /// <summary>
    /// The portable default: an empty <c>data_root</c> names the <c>data</c> folder beside the
    /// executable, created here so the first start of a freshly unzipped bundle succeeds. It never
    /// falls back to AppData, and a bundle that cannot create the folder fails by name.
    /// </summary>
    private static string PortableDataRoot(string path, string appDirectory)
    {
        string dataRoot = Path.Combine(appDirectory, "data");
        try
        {
            Directory.CreateDirectory(dataRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException(
                $"{path}: the portable data folder could not be created: {dataRoot} ({ex.Message})");
        }
        return dataRoot;
    }

    private static JsonElement Section(JsonElement root, string path, string section) =>
        root.TryGetProperty(section, out JsonElement element) && element.ValueKind == JsonValueKind.Object
            ? element
            : throw new BootstrapFailedException($"{path}: section '{section}' is missing or is not an object.");

    private static PhononDevice RequirePhononDevice(JsonElement root, string path)
    {
        JsonElement section = Section(root, path, "phonon");
        string? raw = section.TryGetProperty("device", out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        if (raw is null)
            throw new BootstrapFailedException(
                $"{path}: phonon.device is not set. Set phonon.device to 'cpu' or 'cuda' and restart.");

        return raw switch
        {
            "cpu" => PhononDevice.Cpu,
            "cuda" => PhononDevice.Cuda,
            _ => throw new BootstrapFailedException($"{path}: phonon.device must be 'cpu' or 'cuda', not '{raw}'."),
        };
    }

    private static int RequireCpuThreads(JsonElement root, string path)
    {
        JsonElement section = Section(root, path, "phonon");
        if (!section.TryGetProperty("cpu_threads", out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int threads)
            || (threads != -1 && threads < 1))
        {
            throw new BootstrapFailedException(
                $"{path}: phonon.cpu_threads must be -1 (automatic) or a positive integer.");
        }
        return threads;
    }

    private static LogLevelSetting RequireLogLevel(JsonElement root, string path)
    {
        string? raw = root.TryGetProperty("log", out JsonElement section)
            && section.ValueKind == JsonValueKind.Object
            && section.TryGetProperty("level", out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        if (raw is null)
            throw new BootstrapFailedException(
                $"{path}: log.level is not set. Set log.level to 'error', 'warning', 'info', or 'debug' and restart.");

        return raw switch
        {
            "error" => LogLevelSetting.Error,
            "warning" => LogLevelSetting.Warning,
            "info" => LogLevelSetting.Info,
            "debug" => LogLevelSetting.Debug,
            _ => throw new BootstrapFailedException(
                $"{path}: log.level must be 'error', 'warning', 'info', or 'debug', not '{raw}'."),
        };
    }

    private static int RequireInteger(JsonElement root, string path, string section, string field, int minimum, int maximum)
    {
        JsonElement sectionElement = Section(root, path, section);
        if (!sectionElement.TryGetProperty(field, out JsonElement value))
            throw Fail(path, section, field, minimum, maximum);
        // JsonElement.TryGetInt32 rejects non-integral numbers ("2.5", "2e0") and JSON strings,
        // which is exactly the strictness the field contract needs.
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
            throw Fail(path, section, field, minimum, maximum);
        if (number < minimum || number > maximum)
            throw Fail(path, section, field, minimum, maximum);
        return number;

        static BootstrapFailedException Fail(string path, string section, string field, int minimum, int maximum) =>
            new($"{path}: {section}.{field} must be an integer between {minimum} and {maximum}.");
    }
}

/// <summary>The merged record and the three counts the Settings screen reports after an import.</summary>
public sealed record ConfigImport(AppConfig Config, int Applied, int Kept, int Ignored);
