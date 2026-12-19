using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>
/// The file-backed pronunciation lexicon: the ordered entries of <c>&lt;DATA&gt;/pronunciations.json</c>
/// plus an optional per-book override at <c>&lt;DATA&gt;/pronunciations/&lt;book-stem&gt;.json</c>.
/// Literal entries match whole words by default, regex entries are validated on load and run with
/// a match timeout, and a provider filter limits an entry to one provider case-insensitively.
/// The content hash is empty when no entry is active and otherwise the SHA-256 of the canonical
/// entries, so a resume can detect a lexicon edit without comparing files.
/// </summary>
internal sealed class PronunciationLexicon
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly IReadOnlyList<Entry> _entries;

    private PronunciationLexicon(IReadOnlyList<Entry> entries)
    {
        _entries = entries;
        Count = entries.Count;
        ContentSha256 = entries.Count == 0 ? "" : ComputeHash(entries);
    }

    /// <summary>The lexicon with no entries; applies no replacement and hashes to the empty string.</summary>
    public static PronunciationLexicon Empty { get; } = new([]);

    /// <summary>The number of entries that apply to this lexicon.</summary>
    public int Count { get; }

    /// <summary>The canonical SHA-256 hex of the active entries, or empty when none are active.</summary>
    public string ContentSha256 { get; }

    /// <summary>The global lexicon path under the DATA root.</summary>
    public static string GlobalPath(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "pronunciations.json");

    /// <summary>The per-book override path under the DATA root.</summary>
    public static string BookPath(string dataRoot, string bookStem) =>
        Path.Combine(Path.GetFullPath(dataRoot), "pronunciations", bookStem + ".json");

    /// <summary>
    /// Loads the global lexicon under <paramref name="dataRoot"/>, or <see cref="Empty"/> when the
    /// file does not exist. An existing file path or a path ending in <c>.json</c> is read directly
    /// as a lexicon file.
    /// </summary>
    public static PronunciationLexicon Load(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        string path = File.Exists(dataRoot)
            || (dataRoot.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(dataRoot))
                ? dataRoot
                : GlobalPath(dataRoot);
        List<Entry> entries = ReadFile(path);
        return entries.Count == 0 ? Empty : new PronunciationLexicon(entries);
    }

    /// <summary>
    /// Loads the global lexicon plus the book's override file. Book entries win over a global
    /// entry with the same pattern, regex mode, case mode, and provider; all other global entries
    /// remain in effect after the book entries.
    /// </summary>
    public static PronunciationLexicon LoadForBook(string dataRoot, string bookStem)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        if (string.IsNullOrWhiteSpace(bookStem))
            return Load(dataRoot);
        List<Entry> book = ReadFile(BookPath(dataRoot, bookStem));
        List<Entry> global = ReadFile(GlobalPath(dataRoot));
        if (book.Count == 0 && global.Count == 0)
            return Empty;
        var overridden = new HashSet<EntryKey>(book.Select(entry => entry.Key));
        var combined = new List<Entry>(book.Count + global.Count);
        combined.AddRange(book);
        combined.AddRange(global.Where(entry => !overridden.Contains(entry.Key)));
        return new PronunciationLexicon(combined);
    }

    /// <summary>
    /// Applies every entry admitted by <paramref name="providerId"/> in order. A null provider is
    /// outside every provider-filtered entry, while a null or empty entry provider applies to all.
    /// </summary>
    public string Apply(string text, string? providerId = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_entries.Count == 0)
            return text;
        string result = text;
        foreach (Entry entry in _entries)
        {
            if (entry.Provider is not null
                && (string.IsNullOrEmpty(providerId)
                    || !string.Equals(entry.Provider, providerId, StringComparison.OrdinalIgnoreCase)))
                continue;
            result = entry.Matcher.Replace(result, match => entry.IsRegex ? match.Result(entry.Replacement) : entry.Replacement);
        }
        return result;
    }

    private static List<Entry> ReadFile(string path)
    {
        if (!File.Exists(path))
            return [];
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException($"Pronunciation lexicon could not be read: {path} ({ex.Message})");
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                bytes,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && TryProperty(root, out JsonElement entriesElement, "entries")
                && entriesElement.ValueKind == JsonValueKind.Array)
            {
                root = entriesElement;
            }
            if (root.ValueKind != JsonValueKind.Array)
                throw new BootstrapFailedException($"{path}: pronunciation lexicon must be a JSON array of entries.");
            var entries = new List<Entry>();
            int index = 0;
            foreach (JsonElement item in root.EnumerateArray())
                entries.Add(ParseEntry(path, index++, item));
            return entries;
        }
        catch (JsonException ex)
        {
            throw new BootstrapFailedException($"{path}: invalid JSON ({ex.Message})");
        }
    }

    private static Entry ParseEntry(string path, int index, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new BootstrapFailedException($"{path}: pronunciation entry {index} must be a JSON object.");
        if (!TryProperty(item, out JsonElement patternElement, "pattern")
            || patternElement.ValueKind != JsonValueKind.String
            || patternElement.GetString() is not { Length: > 0 } pattern)
        {
            throw new BootstrapFailedException($"{path}: pronunciation entry {index} must have a non-empty 'pattern'.");
        }
        if (!TryProperty(item, out JsonElement replacementElement, "replacement")
            || replacementElement.ValueKind != JsonValueKind.String)
        {
            throw new BootstrapFailedException($"{path}: pronunciation entry {index} must have a string 'replacement'.");
        }
        string replacement = replacementElement.GetString()!;
        bool isRegex = ReadBoolean(path, index, item, "regex", defaultValue: false);
        bool caseSensitive = ReadBoolean(path, index, item, "case_sensitive", "caseSensitive", defaultValue: true);
        string? provider = ReadProvider(path, index, item);
        if (string.IsNullOrWhiteSpace(provider))
            provider = null;
        string expression = isRegex
            ? pattern
            : $"(?<![\\p{{L}}\\p{{N}}_]){Regex.Escape(pattern)}(?![\\p{{L}}\\p{{N}}_])";
        RegexOptions options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        Regex matcher;
        try
        {
            matcher = new Regex(expression, options, MatchTimeout);
        }
        catch (ArgumentException ex)
        {
            throw new BootstrapFailedException(
                $"{path}: pronunciation entry {index} has an invalid regex pattern '{pattern}': {ex.Message}");
        }
        return new Entry(pattern, replacement, isRegex, caseSensitive, provider, matcher);
    }

    private static bool ReadBoolean(string path, int index, JsonElement item, string name, bool defaultValue) =>
        ReadBoolean(path, index, item, name, null, defaultValue);

    private static bool ReadBoolean(
        string path, int index, JsonElement item, string name, string? alias, bool defaultValue)
    {
        if (!TryProperty(item, out JsonElement value, name, alias))
            return defaultValue;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();
        throw new BootstrapFailedException($"{path}: pronunciation entry {index} field '{name}' must be true or false.");
    }

    private static string? ReadProvider(string path, int index, JsonElement item)
    {
        if (!TryProperty(item, out JsonElement value, "provider") || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        throw new BootstrapFailedException($"{path}: pronunciation entry {index} field 'provider' must be a string or null.");
    }

    private static bool TryProperty(JsonElement item, out JsonElement value, string name, string? alias = null)
    {
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                || (alias is not null && string.Equals(property.Name, alias, StringComparison.OrdinalIgnoreCase)))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string ComputeHash(IReadOnlyList<Entry> entries)
    {
        var canonical = entries
            .Select(entry => new CanonicalEntry(
                entry.Pattern, entry.Replacement, entry.IsRegex, entry.CaseSensitive, entry.Provider))
            .ToArray();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, CanonicalOptions);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed record Entry(
        string Pattern,
        string Replacement,
        bool IsRegex,
        bool CaseSensitive,
        string? Provider,
        Regex Matcher)
    {
        public EntryKey Key => new(Pattern, IsRegex, CaseSensitive, Provider);
    }

    private sealed record EntryKey(string Pattern, bool IsRegex, bool CaseSensitive, string? Provider);

    private sealed record CanonicalEntry(string Pattern, string Replacement, bool Regex, bool CaseSensitive, string? Provider);
}
