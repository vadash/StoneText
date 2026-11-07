using System.Text.Json;

namespace StoneText.App.Voice;

/// <summary>
/// The one place that reads a voice package's clips array: the pool, the catalog, and the
/// file exchange all take their clip entries from here, so a package reads the same in every
/// seam. file and transcript stay required and non-empty while index, start, duration, and
/// golden stay lenient, exactly as the pool always read them. Each caller keeps its own
/// failure outcome: the pool draws nothing, the catalog reports the package by name, and the
/// exchange refuses the file with its line.
/// </summary>
internal static class VoicePackageClips
{
    /// <summary>
    /// Reads the clips array off a parsed voice.json root, or null when the array is missing
    /// or any entry lacks its audio file or transcript.
    /// </summary>
    internal static List<VoicePackageClipMetadata>? ParseClips(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("clips", out JsonElement list)
            || list.ValueKind != JsonValueKind.Array)
            return null;
        var clips = new List<VoicePackageClipMetadata>();
        foreach (JsonElement element in list.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            if (!TryString(element, "file", out string file)
                || !TryString(element, "transcript", out string transcript))
                return null;
            clips.Add(new VoicePackageClipMetadata(
                TryInt(element, "index"),
                TryDouble(element, "start"),
                TryDouble(element, "duration"),
                transcript,
                TryBool(element, "golden"),
                file));
        }
        return clips;
    }

    private static bool TryString(JsonElement element, string property, out string value)
    {
        value = "";
        if (!element.TryGetProperty(property, out JsonElement found)
            || found.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(found.GetString()))
            return false;
        value = found.GetString()!;
        return true;
    }

    private static int TryInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement found) && found.TryGetInt32(out int value)
            ? value
            : 0;

    private static double TryDouble(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement found) && found.TryGetDouble(out double value)
            ? value
            : 0;

    private static bool TryBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement found)
            && found.ValueKind is JsonValueKind.True or JsonValueKind.False
            && found.GetBoolean();
}
