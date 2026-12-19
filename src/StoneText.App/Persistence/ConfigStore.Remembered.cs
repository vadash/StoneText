using System.Text.Json;
using StoneText.App.Bootstrap;
using StoneText.App.Speech;

namespace StoneText.App.Persistence;

/// <summary>The remembered-static-voice half of the config contract: parsing, validation, writing.</summary>
public static partial class ConfigStore
{
    private static readonly IReadOnlyList<RememberedVoice> NoRememberedVoices = Array.Empty<RememberedVoice>();

    private static readonly HashSet<string> RememberedRoleKeys = new(StringComparer.Ordinal)
    {
        "narrator",
        "fallback-female",
        "fallback-male",
        "unknown-speaker",
        "system",
    };

    private static object[] RememberedVoiceDocuments(IReadOnlyList<RememberedVoice> voices)
    {
        var records = new object[voices.Count];
        for (int i = 0; i < voices.Count; i++)
        {
            RememberedVoice voice = voices[i];
            records[i] = new Dictionary<string, object>
            {
                ["role"] = voice.RoleKey,
                ["provider"] = voice.Provider,
                ["voice_id"] = voice.VoiceId,
            };
        }
        return records;
    }

    private static IReadOnlyList<RememberedVoice> RequireRememberedVoices(JsonElement root, string path)
    {
        if (!root.TryGetProperty("remembered_voices", out JsonElement value))
            return NoRememberedVoices;
        if (value.ValueKind != JsonValueKind.Array)
            throw new BootstrapFailedException(
                $"{path}: remembered_voices must be an array of voice records.");

        var voices = new List<RememberedVoice>();
        var roles = new HashSet<string>(StringComparer.Ordinal);
        var references = new HashSet<VoiceReference>();
        int index = 0;
        foreach (JsonElement entry in value.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new BootstrapFailedException($"{path}: remembered_voices[{index}] must be an object.");
            string role = RequireRememberedText(entry, path, index, "role");
            if (!RememberedRoleKeys.Contains(role))
                throw new BootstrapFailedException(
                    $"{path}: remembered_voices[{index}].role must be one of narrator, fallback-female, fallback-male, unknown-speaker, or system, not '{role}'.");
            if (!roles.Add(role))
                throw new BootstrapFailedException(
                    $"{path}: remembered_voices[{index}].role repeats '{role}'; one voice is remembered per role.");
            string provider = RequireRememberedText(entry, path, index, "provider");
            string voiceId = RequireRememberedText(entry, path, index, "voice_id");
            if (!references.Add(new VoiceReference(provider, voiceId)))
                throw new BootstrapFailedException(
                    $"{path}: remembered_voices[{index}] repeats provider '{provider}' and voice_id '{voiceId}' across roles.");
            voices.Add(new RememberedVoice(role, provider, voiceId));
            index++;
        }
        return voices;
    }

    private static string RequireRememberedText(JsonElement entry, string path, int index, string field)
    {
        if (!entry.TryGetProperty(field, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new BootstrapFailedException(
                $"{path}: remembered_voices[{index}].{field} must be a non-empty string.");
        }
        return value.GetString()!;
    }
}
