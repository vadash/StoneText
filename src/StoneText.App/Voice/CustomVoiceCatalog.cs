using System.Security.Cryptography;
using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>The voice area's own half of a provider catalog: its records plus the area revision slice 2 merges beside shipped rows.</summary>
internal sealed record CustomVoiceAreaResult(
    IReadOnlyList<VoiceCatalogRecord> Records,
    string Revision);

/// <summary>
/// Reads the custom voice area, one immediate subfolder per saved package. A package whose
/// metadata cannot be read as a voice is reported by name and converts nothing, never guessed
/// at, so one malformed folder cannot hide its siblings. An absent area reads empty so the
/// merged package revision stays byte-identical with no customs.
/// </summary>
internal static class CustomVoiceCatalog
{
    public static CustomVoiceAreaResult Read(string areaRoot, string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(areaRoot);
        string[] folders;
        try
        {
            folders = Directory.Exists(areaRoot) ? Directory.GetDirectories(areaRoot) : [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return new CustomVoiceAreaResult([], "");
        }
        Array.Sort(folders, StringComparer.Ordinal);

        var records = new List<VoiceCatalogRecord>();
        var payloads = new List<byte[]>(folders.Length);
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(folder);
            byte[]? bytes = TryReadBytes(Path.Combine(folder, "voice.json"));
            if (bytes is null)
            {
                records.Add(Unavailable(providerId, name, $"Package '{name}' has no readable voice.json.", ""));
                continue;
            }
            payloads.Add(bytes);
            records.Add(Normalize(providerId, name, bytes));
        }
        return new CustomVoiceAreaResult(records, AreaRevision(payloads));
    }

    private static string AreaRevision(List<byte[]> payloads)
    {
        if (payloads.Count == 0)
            return "";
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[] payload in payloads)
            hash.AppendData(payload);
        return "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static VoiceCatalogRecord Normalize(string providerId, string folderName, byte[] bytes)
    {
        string revision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        JsonElement root;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            root = document.RootElement.Clone();
        }
        catch (JsonException failure)
        {
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: {failure.Message}", revision);
        }
        if (root.ValueKind != JsonValueKind.Object)
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: the root is not an object.", revision);
        if (!TryInt(root, "schema_version", out int schema) || schema != 1)
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: schema_version must be 1.", revision);
        string? id = OptionalString(root, "id");
        if (string.IsNullOrWhiteSpace(id))
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: id is missing.", revision);
        if (!string.Equals(OptionalString(root, "provider"), providerId, StringComparison.Ordinal))
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: provider '{OptionalString(root, "provider") ?? ""}' does not match '{providerId}'.", revision);
        string? name = OptionalString(root, "name");
        if (string.IsNullOrWhiteSpace(name))
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: name is missing.", revision);
        if (VoicePackageClips.ParseClips(root) is null)
            return Unavailable(providerId, folderName, $"Package '{folderName}' has malformed voice.json: the clips array is missing or a clip entry is missing its audio file or transcript.", revision);
        string? note = OptionalString(root, "note");
        return new VoiceCatalogRecord(
            new VoiceReference(providerId, id),
            BuiltIn: false,
            DisplayName: name,
            Description: string.IsNullOrWhiteSpace(note) ? null : note,
            Gender: MapGender(OptionalString(root, "gender")),
            Accent: MapAccent(OptionalString(root, "accent")),
            SourceRevision: revision,
            Available: true,
            ProblemReason: null);
    }

    private static VoiceCatalogRecord Unavailable(string providerId, string folderName, string reason, string revision) =>
        new(
            new VoiceReference(providerId, folderName),
            BuiltIn: false,
            DisplayName: folderName,
            Description: null,
            Gender: VoiceGender.Unknown,
            Accent: VoiceAccent.Unknown,
            SourceRevision: revision,
            Available: false,
            ProblemReason: reason);

    private static byte[]? TryReadBytes(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? OptionalString(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool TryInt(JsonElement root, string property, out int value)
    {
        value = 0;
        return root.TryGetProperty(property, out JsonElement element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    private static VoiceGender MapGender(string? gender) => gender switch
    {
        { } value when value.Equals("male", StringComparison.OrdinalIgnoreCase) => VoiceGender.Male,
        { } value when value.Equals("female", StringComparison.OrdinalIgnoreCase) => VoiceGender.Female,
        _ => VoiceGender.Unknown,
    };

    private static VoiceAccent MapAccent(string? accent) => accent switch
    {
        { } value when value.Equals("us", StringComparison.OrdinalIgnoreCase) => VoiceAccent.Us,
        { } value when value.Equals("uk", StringComparison.OrdinalIgnoreCase) => VoiceAccent.Uk,
        _ => VoiceAccent.Unknown,
    };
}
