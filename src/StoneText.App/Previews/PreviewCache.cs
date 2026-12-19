using System.Security.Cryptography;
using System.Text;

namespace StoneText.App.Previews;

/// <summary>
/// One cache entry's identity: the provider, voice id, catalog package revision, worker runtime
/// revision, Device mode, the sentence, and the active pronunciation lexicon's content hash. Any
/// field changing makes a different recording, so the whole key is hashed into the file name and
/// a hit needs every field to match.
/// </summary>
internal sealed record PreviewCacheKey(
    string ProviderId,
    string VoiceId,
    string PackageRevision,
    string RuntimeRevision,
    string Device,
    string Sentence,
    string LexiconSha256 = "");

/// <summary>
/// The derived preview store under <c>&lt;DATA&gt;/previews/&lt;provider&gt;/</c>. An entry is
/// written to a temporary file in the provider's own folder and only the final, content-addressed
/// file is a hit, so a half-written preview is never played. Nothing here is user data: callers
/// may evict any entry and a deleted cache costs one warm-up.
/// </summary>
internal sealed class PreviewCache
{
    private const char KeySeparator = '\u001f';

    private readonly string _rootPrefix;

    public PreviewCache(string dataRoot)
    {
        Root = Path.Combine(Path.GetFullPath(dataRoot), "previews");
        _rootPrefix = Root + Path.DirectorySeparatorChar;
    }

    /// <summary>The directory that holds every provider's folder.</summary>
    public string Root { get; }

    /// <summary>The folder one provider's entries live in; entries never cross providers.</summary>
    public string ProviderDirectory(string providerId) => Path.Combine(Root, providerId);

    /// <summary>
    /// The final file for a key. The name is the key's SHA-256 over its fields, so the path is
    /// stable for a key and different keys cannot collide in practice. An empty lexicon hash
    /// keeps the pre-lexicon serialization, so entries recorded without a lexicon still hit.
    /// </summary>
    public string EntryPath(PreviewCacheKey key, string container)
    {
        ValidateContainer(container);
        return Path.Combine(ProviderDirectory(key.ProviderId), $"{FileName(key)}.{container}");
    }

    /// <summary>
    /// A fresh temporary path in the key's provider folder. Every call is unique, so a user
    /// preview and a background warm-up never write over each other's temporary file.
    /// </summary>
    public string NewTemporaryPath(PreviewCacheKey key, string container)
    {
        ValidateContainer(container);
        return Path.Combine(ProviderDirectory(key.ProviderId), $"{FileName(key)}.{Guid.NewGuid():N}.tmp");
    }

    /// <summary>
    /// True only when the final file exists. A temporary file is never a hit, and an entry that
    /// another process is still writing is still a miss.
    /// </summary>
    public bool TryGet(PreviewCacheKey key, string container, out string path)
    {
        string final = EntryPath(key, container);
        if (File.Exists(final))
        {
            path = final;
            return true;
        }
        path = string.Empty;
        return false;
    }

    /// <summary>
    /// Renames a completed temporary file into place as the only way an entry becomes visible. The
    /// provider folder is created first; an existing entry is replaced.
    /// </summary>
    public void Commit(PreviewCacheKey key, string container, string temporaryPath)
    {
        string final = EntryPath(key, container);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(temporaryPath, final, overwrite: true);
    }

    /// <summary>
    /// Deletes an entry, for instance after it failed to decode. Only a path inside this cache's
    /// previews root is deleted, since the store is derived data and never owns anything else; a
    /// file that is already gone, or that another process holds, is not an error for the caller
    /// reporting the decode failure.
    /// </summary>
    public void Evict(string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            File.Delete(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void ValidateContainer(string container)
    {
        if (string.IsNullOrWhiteSpace(container))
            throw new ArgumentException("A preview container is required.", nameof(container));
    }

    private static string FileName(PreviewCacheKey key)
    {
        string joined = key.LexiconSha256.Length == 0
            ? string.Join(
                KeySeparator,
                key.ProviderId,
                key.VoiceId,
                key.PackageRevision,
                key.RuntimeRevision,
                key.Device,
                key.Sentence)
            : string.Join(
                KeySeparator,
                key.ProviderId,
                key.VoiceId,
                key.PackageRevision,
                key.RuntimeRevision,
                key.Device,
                key.Sentence,
                key.LexiconSha256);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }
}
