using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>
/// One drawn pool clip: the absolute audio path and the verbatim transcript the worker
/// passes as the cloning reference.
/// </summary>
internal sealed record CustomVoiceReferenceClip(string AudioPath, string Transcript);

/// <summary>
/// Reads one custom voice pool from disk per draw: the folder name is the voice id, and the
/// clips come from voice.json. A draw returns false when the folder, the metadata, or the
/// drawn clip file cannot be read, so the caller rejects the chunk as unusable.
/// </summary>
internal sealed class CustomVoicePool(string areaRoot)
{
    public bool TryDraw(VoiceReference voice, out CustomVoiceReferenceClip? clip)
    {
        clip = null;
        List<VoicePackageClipMetadata>? clips = ReadClips(voice.VoiceId);
        if (clips is null || clips.Count == 0)
            return false;
        VoicePackageClipMetadata drawn = clips[Random.Shared.Next(clips.Count)];
        if (string.IsNullOrWhiteSpace(drawn.File))
            return false;
        string audioPath = Path.GetFullPath(Path.Combine(areaRoot, voice.VoiceId, drawn.File));
        if (!File.Exists(audioPath))
            return false;
        clip = new CustomVoiceReferenceClip(audioPath, drawn.Transcript);
        return true;
    }

    private List<VoicePackageClipMetadata>? ReadClips(string voiceId)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(areaRoot, voiceId, "voice.json"));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return VoicePackageClips.ParseClips(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
