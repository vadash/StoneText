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
        if (!TryReadUsableClips(voice, out List<VoicePackageFolderClip> clips, out _))
        {
            clip = null;
            return false;
        }
        if (excludeAudioPath is not null)
        {
            List<VoicePackageFolderClip> remaining = clips
                .Where(candidate => !SamePath(candidate.WavPath, excludeAudioPath))
                .ToList();
            if (remaining.Count > 0)
                clips = remaining;
        }
        return TryCreateReference(clips[Random.Shared.Next(clips.Count)], out clip);
    }

    /// <summary>
    /// Selects the synthesis reference clip. Attempt 0 pins the saved golden clip, falling back to
    /// the first usable clip in natural filename order. Retry attempts rotate through the other
    /// usable clips, and a single-clip pool keeps its only clip.
    /// </summary>
    public bool TrySelectForSynthesis(VoiceReference voice, int attemptIndex, out CustomVoiceReferenceClip? clip)
    {
        if (!TryReadUsableClips(voice, out List<VoicePackageFolderClip> clips, out string? goldenClip))
        {
            clip = null;
            return false;
        }
        VoicePackageFolderClip pinned = clips[0];
        if (goldenClip is not null)
        {
            VoicePackageFolderClip? match = clips.FirstOrDefault(candidate =>
                string.Equals(Path.GetFileName(candidate.WavPath), goldenClip, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                pinned = match;
        }
        VoicePackageFolderClip selected = pinned;
        if (attemptIndex > 0)
        {
            List<VoicePackageFolderClip> others = clips
                .Where(candidate => !SamePath(candidate.WavPath, pinned.WavPath!))
                .ToList();
            if (others.Count > 0)
                selected = others[(attemptIndex - 1) % others.Count];
        }
        return TryCreateReference(selected, out clip);
    }

    private bool TryReadUsableClips(VoiceReference voice, out List<VoicePackageFolderClip> clips, out string? goldenClip)
    {
        clips = [];
        goldenClip = null;
        string? folder = SafeFolder(areaRoot, voice.VoiceId);
        if (folder is null || !Directory.Exists(folder))
            return false;
        VoicePackageReadResult package = ReadPackage(folder);
        if (package.Metadata is null || !string.Equals(package.Metadata.Provider, voice.Provider, StringComparison.Ordinal))
            return false;
        clips = package.Clips.Where(candidate => candidate.IsUsable).ToList();
        if (clips.Count == 0)
            return false;
        goldenClip = package.Metadata.GoldenClip;
        return true;
    }

    private static bool TryCreateReference(VoicePackageFolderClip selected, out CustomVoiceReferenceClip? clip)
    {
        clip = null;
        if (selected.WavPath is null || !File.Exists(selected.WavPath))
            return false;
        clip = new CustomVoiceReferenceClip(Path.GetFullPath(selected.WavPath), selected.Transcript!);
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
