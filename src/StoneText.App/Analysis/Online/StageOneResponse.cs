using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Analysis.Online;

/// <summary>One declared block-local Stage 1 speaker, with its id, name, aliases, gender tag,
/// coarse age bucket, and model proper-name flag.</summary>
internal sealed record StageOneSpeaker(
    string Id,
    string Name,
    IReadOnlyList<string> Aliases,
    string Gender,
    bool Viewpoint,
    bool? Proper = null,
    string Age = "unknown");

/// <summary>One parsed Stage 1 reply: the declared speakers and the keyed-sentence assignments.</summary>
internal sealed record StageOneResult(
    IReadOnlyList<StageOneSpeaker> Speakers,
    IReadOnlyDictionary<string, string> Assignments)
{
    /// <summary>
    /// Parses one Stage 1 reply. Missing aliases, gender, age, viewpoint, and proper default to
    /// empty, unknown, unknown, false, and undecided; an unusable gender or age value stays
    /// unknown and an unusable proper value stays undecided. A speaker row with the reserved
    /// id "U" or "N" is dropped. Assignments may be a flat object or a grounded array of
    /// key/type/cue/speaker rows; outer markdown fences are stripped. A malformed reply or a
    /// reply without the speakers array and assignments fails the named block.
    /// </summary>
    public static StageOneResult Parse(string json, string blockName)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(blockName);
        try
        {
            using JsonDocument document = JsonDocument.Parse(StripMarkdownFences(json));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("speakers", out JsonElement rawSpeakers)
                || rawSpeakers.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("assignments", out JsonElement rawAssignments)
                || rawAssignments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            {
                throw Malformed(blockName, "missing the speakers array or assignments object or array");
            }

            List<StageOneSpeaker> speakers = [];
            foreach (JsonElement speaker in rawSpeakers.EnumerateArray())
            {
                if (speaker.ValueKind != JsonValueKind.Object
                    || !speaker.TryGetProperty("id", out JsonElement rawId)
                    || rawId.ValueKind != JsonValueKind.String
                    || !speaker.TryGetProperty("name", out JsonElement rawName)
                    || rawName.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string id = rawId.GetString()!.Trim();
                string name = rawName.GetString()!.Trim();
                if (id.Length == 0
                    || name.Length == 0
                    || string.Equals(id, "U", StringComparison.OrdinalIgnoreCase)
                    || StageOneProjection.IsNarratorCode(id))
                {
                    continue;
                }

                List<string> aliases = [];
                if (speaker.TryGetProperty("aliases", out JsonElement rawAliases)
                    && rawAliases.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement alias in rawAliases.EnumerateArray())
                    {
                        if (alias.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(alias.GetString()))
                        {
                            aliases.Add(alias.GetString()!);
                        }
                    }
                }

                string gender = "unknown";
                if (speaker.TryGetProperty("gender", out JsonElement rawGender)
                    && rawGender.ValueKind == JsonValueKind.String)
                {
                    string? value = rawGender.GetString()?.Trim();
                    if (string.Equals(value, "male", StringComparison.OrdinalIgnoreCase))
                    {
                        gender = "male";
                    }
                    else if (string.Equals(value, "female", StringComparison.OrdinalIgnoreCase))
                    {
                        gender = "female";
                    }
                }

                string? rawAgeValue = speaker.TryGetProperty("age", out JsonElement rawAge)
                    && rawAge.ValueKind == JsonValueKind.String
                        ? rawAge.GetString()
                        : null;
                string age = VoiceAgeText.Word(VoiceAgeText.Parse(rawAgeValue));

                bool viewpoint = speaker.TryGetProperty("viewpoint", out JsonElement rawViewpoint)
                    && rawViewpoint.ValueKind == JsonValueKind.True;
                bool? proper = null;
                if (speaker.TryGetProperty("proper", out JsonElement rawProper))
                {
                    if (rawProper.ValueKind == JsonValueKind.True)
                    {
                        proper = true;
                    }
                    else if (rawProper.ValueKind == JsonValueKind.False)
                    {
                        proper = false;
                    }
                }
                speakers.Add(new StageOneSpeaker(id, name, aliases, gender, viewpoint, proper, age));
            }

            Dictionary<string, string> assignments = new(StringComparer.Ordinal);
            if (rawAssignments.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in rawAssignments.EnumerateObject())
                {
                    AddAssignment(
                        assignments,
                        property.Name,
                        property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null);
                }
            }
            else
            {
                foreach (JsonElement row in rawAssignments.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    AddAssignment(
                        assignments,
                        StringProperty(row, "k") ?? StringProperty(row, "key"),
                        StringProperty(row, "s") ?? StringProperty(row, "speaker"));
                }
            }

            return new StageOneResult(speakers, assignments);
        }
        catch (JsonException exception)
        {
            throw Malformed(blockName, exception.Message);
        }
    }

    private static string? StringProperty(JsonElement row, string name) =>
        row.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void AddAssignment(
        Dictionary<string, string> assignments,
        string? rawKey,
        string? rawValue)
    {
        string key = (rawKey ?? string.Empty).Trim();
        if (key.Length >= 2 && key[0] == '[' && key[^1] == ']')
        {
            key = key[1..^1].Trim();
        }

        string value = (rawValue ?? string.Empty).Trim();
        if (key.Length == 0 || value.Length == 0)
        {
            return;
        }

        if (string.Equals(value, "n", StringComparison.OrdinalIgnoreCase))
        {
            value = "N";
        }
        else if (string.Equals(value, "u", StringComparison.OrdinalIgnoreCase))
        {
            value = "U";
        }

        assignments[key] = value;
    }

    private static string StripMarkdownFences(string json)
    {
        string text = json.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        string rest = text[3..];
        int newline = rest.IndexOf('\n');
        if (newline >= 0)
        {
            string firstLine = rest[..newline].Trim();
            bool tagOnly = firstLine.Length == 0 || firstLine.All(char.IsLetter);
            if (tagOnly)
            {
                rest = rest[(newline + 1)..];
            }
        }

        rest = rest.Trim();
        return rest.EndsWith("```", StringComparison.Ordinal)
            ? rest[..^3].Trim()
            : rest;
    }

    private static AnalysisFailedException Malformed(string blockName, string detail) =>
        new(
            "Online analysis block '" + blockName + "' returned unusable Stage 1 JSON: " + detail + ".",
            AnalysisFailureKind.WorkerReported);
}
