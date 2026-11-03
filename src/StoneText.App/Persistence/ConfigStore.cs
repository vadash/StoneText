using System.Text;
using System.Text.Json;
using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>
/// Loads, validates, and saves the executable-adjacent <c>config.json</c>. Missing or malformed JSON,
/// unknown schema, a relative root, and out-of-range values are rejected by field name with the
/// full config path in every message; there is no fallback, no AppData path, and no hidden default,
/// so edits apply only after a restart. Schema 3 and schema 4 are refused by name with the schema-5
/// shape; there is no migration. The one default is the portable one: an empty <c>data_root</c>
/// means the <c>data</c> folder beside the executable.
/// </summary>
public static class ConfigStore
{
    private const int SchemaVersion = 5;

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private const string SchemaFiveShape =
        """{ "schema_version": 5, "data_root": "", "edge": { "concurrency": 10 }, "phonon": { "device": "cpu", "cpu_threads": -1, "gpu_requests": 2 }, "omnivoice": { "gpu_requests": 2 }, "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }, "log": { "level": "error" } }""";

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
    /// Writes the record as the schema-5 document beside the executable. The document runs through
    /// <see cref="Parse"/> before the file is touched, so a rejected value never replaces the
    /// previous bytes. A write failure surfaces as a configuration error with the file untouched.
    /// </summary>
    public static void Save(AppConfig config, string appDirectory)
    {
        string path = Path.Combine(appDirectory, "config.json");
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

    private static AppConfig Parse(string json, string path, string appDirectory)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException ex)
        {
            throw new BootstrapFailedException($"Configuration file is not valid JSON: {path} ({ex.Message})");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new BootstrapFailedException($"Configuration file must contain a JSON object: {path}");

            RequireSchemaVersion(root, path);
            string dataRoot = RequireDataRoot(root, path, appDirectory);
            int edgeConcurrency = RequireInteger(root, path, "edge", "concurrency", 1, 16);
            int phononCpuThreads = RequireCpuThreads(root, path);
            int phononGpuRequests = RequireInteger(root, path, "phonon", "gpu_requests", 1, 4);
            PhononDevice phononDevice = RequirePhononDevice(root, path);
            int omniVoiceGpuRequests = RequireInteger(root, path, "omnivoice", "gpu_requests", 1, 4);
            int exportConcurrency = RequireInteger(root, path, "export", "concurrency", 1, 16);
            int bitrate = RequireInteger(root, path, "export", "bitrate_bps", 500, 256_000);
            int compression = RequireInteger(root, path, "export", "compression_level", 0, 10);
            LogLevelSetting logLevel = RequireLogLevel(root, path);

            return new AppConfig(
                dataRoot,
                edgeConcurrency,
                phononCpuThreads,
                phononGpuRequests,
                phononDevice,
                omniVoiceGpuRequests,
                exportConcurrency,
                bitrate,
                compression,
                logLevel);
        }
    }

    private static string Serialize(AppConfig config) => JsonSerializer.Serialize(
        new
        {
            schema_version = SchemaVersion,
            data_root = config.DataRoot,
            edge = new { concurrency = config.EdgeConcurrency },
            phonon = new
            {
                device = config.PhononDevice == PhononDevice.Cuda ? "cuda" : "cpu",
                cpu_threads = config.PhononCpuThreads,
                gpu_requests = config.PhononGpuRequests,
            },
            omnivoice = new { gpu_requests = config.OmniVoiceGpuRequests },
            export = new
            {
                concurrency = config.ExportConcurrency,
                bitrate_bps = config.ExportBitrateBps,
                compression_level = config.ExportCompressionLevel,
            },
            log = new { level = LogLevelName(config.LogLevel) },
        },
        SerializerOptions);

    private static string LogLevelName(LogLevelSetting level) => level switch
    {
        LogLevelSetting.Error => "error",
        LogLevelSetting.Warning => "warning",
        LogLevelSetting.Info => "info",
        LogLevelSetting.Debug => "debug",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "log.level is not a supported level."),
    };

    private static void RequireSchemaVersion(JsonElement root, string path)
    {
        if (!root.TryGetProperty("schema_version", out JsonElement value))
            throw new BootstrapFailedException($"{path}: schema_version is required.");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version))
            throw new BootstrapFailedException($"{path}: schema_version must be an integer, not {value.GetRawText()}.");
        if (version == 4)
            throw new BootstrapFailedException(
                $"{path}: schema 4 is not migrated. Add the required log.level and set schema_version to 5: {SchemaFiveShape}");
        if (version != SchemaVersion)
            throw new BootstrapFailedException(
                $"{path}: schema_version {version} is not supported; this build reads schema {SchemaVersion}: {SchemaFiveShape}");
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
