using System.Security.Cryptography;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>The voice area's own half of a provider catalog: its records plus the area revision slice 2 merges beside shipped rows.</summary>
internal sealed record CustomVoiceAreaResult(
    IReadOnlyList<VoiceCatalogRecord> Records,
    string Revision);

/// <summary>Reads the custom voice area with folder names as voice identity and filesystem clips as audio.</summary>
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
            VoicePackageReadResult package = VoicePackageClips.Read(folder);
            if (package.MetadataBytes is not null)
                payloads.Add(package.MetadataBytes);
            records.Add(Normalize(providerId, name, package));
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

    private static VoiceCatalogRecord Normalize(string providerId, string folderName, VoicePackageReadResult package)
    {
        string revision = package.MetadataBytes is null
            ? ""
            : "sha256:" + Convert.ToHexStringLower(SHA256.HashData(package.MetadataBytes));
        if (package.Metadata is null)
        {
            return Unavailable(
                providerId,
                folderName,
                folderName,
                $"Package '{folderName}' has malformed voice.json: {package.MetadataProblem?.Trim() ?? "the metadata is missing."}",
                revision);
        }
        if (!string.Equals(package.Metadata.Provider, providerId, StringComparison.Ordinal))
        {
            return Unavailable(
                providerId,
                folderName,
                folderName,
                $"Package '{folderName}' has malformed voice.json: provider '{package.Metadata.Provider}' does not match '{providerId}'.",
                revision,
                package.Metadata.AccentCode);
        }
        VoicePackageFolderClip[] unusable = package.Clips
            .Where(clip => !clip.IsUsable)
            .ToArray();
        string damage = string.Join(" ", package.Clips
            .Where(clip => clip.ProblemReason is not null)
            .Select(clip => clip.ProblemReason));
        if (!package.Clips.Any(clip => clip.IsUsable))
        {
            return Unavailable(
                providerId,
                folderName,
                package.Metadata.Name,
                unusable.Length == 0
                    ? $"Package '{folderName}' has no usable clips."
                    : $"Package '{folderName}' has no usable clips: {damage}",
                revision,
                package.Metadata.AccentCode);
        }
        return new VoiceCatalogRecord(
            new VoiceReference(providerId, folderName),
            BuiltIn: false,
            DisplayName: package.Metadata.Name,
            Description: string.IsNullOrWhiteSpace(package.Metadata.Note) ? null : package.Metadata.Note,
            Gender: package.Metadata.Gender,
            Accent: package.Metadata.Accent,
            SourceRevision: revision,
            Available: true,
            ProblemReason: damage.Length == 0 ? null : damage,
            AccentCode: package.Metadata.AccentCode,
            Age: VoiceAgeText.Parse(package.Metadata.Age));
    }

    private static VoiceCatalogRecord Unavailable(
        string providerId,
        string voiceId,
        string displayName,
        string reason,
        string revision,
        string? accentCode = null) =>
        new(
            new VoiceReference(providerId, voiceId),
            BuiltIn: false,
            DisplayName: displayName,
            Description: null,
            Gender: VoiceGender.Unknown,
            Accent: VoiceAccent.Unknown,
            SourceRevision: revision,
            Available: false,
            ProblemReason: reason,
            AccentCode: accentCode);
}
