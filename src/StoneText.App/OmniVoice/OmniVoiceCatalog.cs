using System.Text;
using System.Text.Json;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.OmniVoice;

/// <summary>
/// One catalog row: a designed voice's identity, the metadata this application shows, and the
/// provider's own instruct string. The design string is the provider fact the catalog exists
/// for; the display name, gender, and accent are our metadata and are never parsed out of it.
/// </summary>
internal sealed record OmniVoiceDesignRow(
    string VoiceId,
    string DisplayName,
    string? Description,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Design);

/// <summary>
/// Reads the pinned OmniVoice catalog, a JSONL file of designed voice rows shipped with the
/// worker. The file is strict on purpose: every row must name its voice, display metadata, and
/// design specification, because a row that cannot be read as a voice is a broken bundle rather
/// than a voice this application may silently drop. A local catalog has no upstream that could
/// have moved, so a read is the file itself and never a freshness verdict.
/// </summary>
internal static class OmniVoiceCatalog
{
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, CachedCatalog> Cache = new(StringComparer.Ordinal);

    public static TtsCatalogResult Read(string catalogPath) => Result(catalogPath, ReadRows(catalogPath));

    /// <summary>The normalized records for already parsed rows, with the file's own revision.</summary>
    public static TtsCatalogResult Result(string catalogPath, IReadOnlyList<OmniVoiceDesignRow> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogPath);
        ArgumentNullException.ThrowIfNull(rows);
        string revision = "sha256:" + AtomicFile.Sha256HexOfFile(catalogPath);
        var records = rows.Select(row => new VoiceCatalogRecord(
            new VoiceReference(OmniVoiceProvider.ProviderId, row.VoiceId),
            BuiltIn: true,
            DisplayName: row.DisplayName,
            Description: row.Description,
            row.Gender,
            row.Accent,
            SourceRevision: revision,
            Available: true,
            ProblemReason: null)).ToArray();
        return new TtsCatalogResult(
            records,
            revision,
            new DateTimeOffset(File.GetLastWriteTimeUtc(catalogPath), TimeSpan.Zero));
    }

    /// <summary>
    /// The catalog's design rows, or a named provider-unavailable failure that carries the file
    /// path and, for a bad row, its 1-based line number. The whole read fails on one bad row: a
    /// pinned file either names every voice completely or the bundle is broken.
    /// </summary>
    public static IReadOnlyList<OmniVoiceDesignRow> ReadRows(string catalogPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogPath);
        if (!File.Exists(catalogPath))
        {
            throw new TtsFailedException(
                $"The pinned OmniVoice catalog is missing: {catalogPath}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }

        string fullPath = Path.GetFullPath(catalogPath);
        long length;
        long ticks;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                throw new TtsFailedException(
                    $"The pinned OmniVoice catalog is missing: {catalogPath}.",
                    TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
            }
            length = info.Length;
            ticks = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TtsFailedException(
                $"The OmniVoice catalog could not be read: {catalogPath} ({ex.Message}).",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }
        lock (CacheGate)
        {
            if (Cache.TryGetValue(fullPath, out CachedCatalog? cached)
                && cached.Length == length
                && cached.Ticks == ticks)
            {
                return cached.Rows;
            }
        }

        var rows = new List<OmniVoiceDesignRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var reader = new StreamReader(catalogPath, Encoding.UTF8);
            int lineNumber = 0;
            while (reader.ReadLine() is { } line)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                OmniVoiceDesignRow row = ParseRow(line, catalogPath, lineNumber);
                if (!seen.Add(row.VoiceId))
                {
                    throw Invalid(
                        catalogPath, lineNumber, $"the voice id '{row.VoiceId}' is already defined");
                }
                rows.Add(row);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TtsFailedException(
                $"The OmniVoice catalog could not be read: {catalogPath} ({ex.Message}).",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }
        lock (CacheGate)
            Cache[fullPath] = new CachedCatalog(length, ticks, rows);
        return rows;
    }

    private sealed record CachedCatalog(long Length, long Ticks, IReadOnlyList<OmniVoiceDesignRow> Rows);

    private static OmniVoiceDesignRow ParseRow(string line, string catalogPath, int lineNumber)
    {
        JsonElement row;
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            row = document.RootElement.Clone();
        }
        catch (JsonException error)
        {
            throw Invalid(catalogPath, lineNumber, $"the line is not valid JSON ({error.Message})");
        }
        if (row.ValueKind != JsonValueKind.Object)
            throw Invalid(catalogPath, lineNumber, "the row is not a JSON object");

        string voiceId = Required(row, "voice_id", catalogPath, lineNumber);
        string displayName = Required(row, "name", catalogPath, lineNumber);
        string language = Required(row, "language", catalogPath, lineNumber);
        if (!string.Equals(language, "en", StringComparison.Ordinal))
        {
            throw Invalid(catalogPath, lineNumber, $"the language '{language}' is not supported");
        }
        string genderText = Required(row, "gender", catalogPath, lineNumber);
        VoiceGender gender = genderText switch
        {
            "female" => VoiceGender.Female,
            "male" => VoiceGender.Male,
            _ => throw Invalid(catalogPath, lineNumber, $"the gender '{genderText}' is unknown"),
        };
        string locale = Required(row, "locale", catalogPath, lineNumber);
        VoiceAccent accent = locale switch
        {
            "en-us" => VoiceAccent.Us,
            "en-gb" => VoiceAccent.Uk,
            _ => throw Invalid(catalogPath, lineNumber, $"the locale '{locale}' is unknown"),
        };
        string design = Required(row, "design", catalogPath, lineNumber);
        string? description = row.TryGetProperty("description", out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;
        return new OmniVoiceDesignRow(voiceId, displayName, description, gender, accent, design);
    }

    private static string Required(JsonElement row, string property, string catalogPath, int lineNumber)
    {
        if (!row.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw Invalid(catalogPath, lineNumber, $"the required '{property}' field is missing or blank");
        }
        return value.GetString()!;
    }

    private static TtsFailedException Invalid(string catalogPath, int lineNumber, string reason) =>
        new($"OmniVoice catalog {catalogPath} line {lineNumber}: {reason}.",
            TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
}
