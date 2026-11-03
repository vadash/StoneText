using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Persistence;

/// <summary>
/// The last completed voice catalog, kept beside the other derived state under the DATA root.
/// A catalog is a statement about which voices exist, not a book fact, so the casting screen can
/// offer the last known voices on the first frame of a launch while the startup refresh talks to
/// the providers again. The cache is derived and expendable: a missing, unreadable, or malformed
/// file is simply no cache, never a startup failure.
/// </summary>
internal static class CatalogCache
{
    private const string FileName = "voices.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
    };

    /// <summary>The cached catalog and the per-provider revisions it was merged from, or null when none is readable.</summary>
    public static CachedCatalog? Load(string dataRoot)
    {
        string path = Path.Combine(dataRoot, "catalog", FileName);
        try
        {
            if (!File.Exists(path))
                return null;
            byte[] bytes = File.ReadAllBytes(path);
            CatalogDocument? document = JsonSerializer.Deserialize<CatalogDocument>(bytes, Options);
            if (document?.Catalog is not { Records.Count: > 0 } catalog)
                return null;
            var revisions = document.Revisions is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(document.Revisions, StringComparer.Ordinal);
            return new CachedCatalog(catalog, revisions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Writes one merged catalog atomically; a failed write leaves the previous cache intact.</summary>
    public static void Save(string dataRoot, TtsCatalogResult catalog, IReadOnlyDictionary<string, string> revisions)
    {
        string directory = Path.Combine(dataRoot, "catalog");
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            var document = new CatalogDocument(catalog, new Dictionary<string, string>(revisions, StringComparer.Ordinal));
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Options);
            AtomicFile.WriteAllBytesAtomic(path, bytes, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is derived: a failed save never blocks the read that produced it.
        }
    }

    private sealed record CatalogDocument(
        TtsCatalogResult Catalog,
        IReadOnlyDictionary<string, string> Revisions);
}

/// <summary>The cached catalog with the provider revisions it names, as the workflow's facts hold both.</summary>
internal sealed record CachedCatalog(
    TtsCatalogResult Catalog,
    IReadOnlyDictionary<string, string> Revisions);
