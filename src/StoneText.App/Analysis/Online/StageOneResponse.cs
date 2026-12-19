using System.Text.Json;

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
    /// id "U" or "N" is dropped. A malformed
    /// reply or a reply without the speakers array and assignments object fails the named block.
    /// </summary>
    public static StageOneResult Parse(string json, string blockName)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(blockName);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("speakers", out JsonElement rawSpeakers)
                || rawSpeakers.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("assignments", out JsonElement rawAssignments)
                || rawAssignments.ValueKind != JsonValueKind.Object)
            {
                throw Malformed(blockName, "missing the speakers array or assignments object");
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

                string age = "unknown";
                if (speaker.TryGetProperty("age", out JsonElement rawAge)
                    && rawAge.ValueKind == JsonValueKind.String)
                {
                    string? value = rawAge.GetString()?.Trim();
                    if (string.Equals(value, "child", StringComparison.OrdinalIgnoreCase))
                    {
                        age = "child";
                    }
                    else if (string.Equals(value, "young", StringComparison.OrdinalIgnoreCase))
                    {
                        age = "young";
                    }
                    else if (string.Equals(value, "adult", StringComparison.OrdinalIgnoreCase))
                    {
                        age = "adult";
                    }
                    else if (string.Equals(value, "elderly", StringComparison.OrdinalIgnoreCase))
                    {
                        age = "elderly";
                    }
                }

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
            foreach (JsonProperty property in rawAssignments.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    assignments[property.Name] = property.Value.GetString()!;
                }
            }

            return new StageOneResult(speakers, assignments);
        }
        catch (JsonException exception)
        {
            throw Malformed(blockName, exception.Message);
        }
    }

    private static AnalysisFailedException Malformed(string blockName, string detail) =>
        new(
            "Online analysis block '" + blockName + "' returned unusable Stage 1 JSON: " + detail + ".",
            AnalysisFailureKind.WorkerReported);
}
