using System.Text.Json;
using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>
/// Loads and validates the executable-adjacent <c>config.json</c>. Missing or malformed JSON,
/// unknown schema, a relative root, and out-of-range values are rejected by field name with the
/// full config path in every message; there is no fallback, no AppData path, and no hidden default,
/// so edits apply only after a restart. The one default is the portable one: an empty
/// <c>data_root</c> means the <c>data</c> folder beside the executable.
/// </summary>
public static class ConfigStore
{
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
            int edgeConcurrency = RequireInteger(root, path, "edge", "concurrency", 1, int.MaxValue);
            int phononConcurrency = RequireInteger(root, path, "phonon", "concurrency", 1, int.MaxValue);
            PhononDevice phononDevice = RequirePhononDevice(root, path);
            int exportConcurrency = RequireInteger(root, path, "export", "concurrency", 1, int.MaxValue);
            int bitrate = RequireInteger(root, path, "export", "bitrate_bps", 500, 256_000);
            int compression = RequireInteger(root, path, "export", "compression_level", 0, 10);

            return new AppConfig(dataRoot, edgeConcurrency, phononConcurrency, phononDevice, exportConcurrency, bitrate, compression);
        }
    }

    private static void RequireSchemaVersion(JsonElement root, string path)
    {
        if (!root.TryGetProperty("schema_version", out JsonElement value))
            throw new BootstrapFailedException($"{path}: schema_version is required.");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version) || version != 3)
            throw new BootstrapFailedException($"{path}: schema_version must be 3.");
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

    private static PhononDevice RequirePhononDevice(JsonElement root, string path)
    {
        // Load reads phonon.concurrency first, so the section exists and is an object here.
        JsonElement section = root.GetProperty("phonon");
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

    private static int RequireInteger(JsonElement root, string path, string section, string field, int minimum, int maximum)
    {
        if (!root.TryGetProperty(section, out JsonElement sectionElement) || sectionElement.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path}: section '{section}' is missing or is not an object.");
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
            maximum == int.MaxValue
                ? new BootstrapFailedException($"{path}: {section}.{field} must be a positive integer.")
                : new BootstrapFailedException($"{path}: {section}.{field} must be an integer between {minimum} and {maximum}.");
    }
}
