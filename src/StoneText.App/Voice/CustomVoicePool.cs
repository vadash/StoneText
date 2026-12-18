using System.Text;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>One drawn pool clip: the absolute audio path and verbatim sidecar text.</summary>
internal sealed record CustomVoiceReferenceClip(string AudioPath, string Transcript);

/// <summary>
/// Reads one custom voice pool from disk per draw with folder names as voice identity. A draw can
/// exclude the clip the previous request used, so a regeneration of the same voice gets a
/// different zero-shot reference; a pool with no other usable clip still draws its only one.
/// </summary>
internal sealed class CustomVoicePool(string areaRoot)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CachedPackage> _packages = new(StringComparer.Ordinal);

    public bool TryDraw(VoiceReference voice, out CustomVoiceReferenceClip? clip, string? excludeAudioPath = null)
    {
        clip = null;
        string? folder = SafeFolder(areaRoot, voice.VoiceId);
        if (folder is null || !Directory.Exists(folder))
            return false;
        VoicePackageReadResult package = ReadPackage(folder);
        if (package.Metadata is null || !string.Equals(package.Metadata.Provider, voice.Provider, StringComparison.Ordinal))
            return false;
        List<VoicePackageFolderClip> clips = package.Clips.Where(candidate => candidate.IsUsable).ToList();
        if (clips.Count == 0)
            return false;
        if (excludeAudioPath is not null)
        {
            List<VoicePackageFolderClip> remaining = clips
                .Where(candidate => !SamePath(candidate.WavPath, excludeAudioPath))
                .ToList();
            if (remaining.Count > 0)
                clips = remaining;
        }
        VoicePackageFolderClip drawn = clips[Random.Shared.Next(clips.Count)];
        if (drawn.WavPath is null || !File.Exists(drawn.WavPath))
            return false;
        clip = new CustomVoiceReferenceClip(Path.GetFullPath(drawn.WavPath), drawn.Transcript!);
        return true;
    }

    private VoicePackageReadResult ReadPackage(string folder)
    {
        string? stamp = TryFolderStamp(folder);
        if (stamp is not null)
        {
            lock (_gate)
            {
                if (_packages.TryGetValue(folder, out CachedPackage? cached)
                    && string.Equals(cached.Stamp, stamp, StringComparison.Ordinal))
                    return cached.Package;
            }
        }
        VoicePackageReadResult package = VoicePackageClips.Read(folder);
        if (stamp is not null)
        {
            lock (_gate)
                _packages[folder] = new CachedPackage(stamp, package);
        }
        return package;
    }

    private static string? TryFolderStamp(string folder)
    {
        try
        {
            string[] files = Directory.GetFiles(folder);
            Array.Sort(files, StringComparer.Ordinal);
            var stamp = new StringBuilder();
            foreach (string file in files)
            {
                var info = new FileInfo(file);
                stamp.Append(Path.GetFileName(file)).Append('|')
                    .Append(info.Length).Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
            }
            return stamp.ToString();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record CachedPackage(string Stamp, VoicePackageReadResult Package);

    private static bool SamePath(string? left, string right) =>
        left is not null
        && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static string? SafeFolder(string areaRoot, string voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId)
            || !string.Equals(Path.GetFileName(voiceId), voiceId, StringComparison.Ordinal))
            return null;
        if (voiceId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || voiceId.Contains(':'))
            return null;
        return Path.GetFullPath(Path.Combine(Path.GetFullPath(areaRoot), voiceId));
    }
}
