using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>
/// Reads the hand-edited provider env beside the executable: one JSON object per line (JSONL),
/// in failover order. Every line must carry the seven required fields (<c>name</c>, <c>type</c>,
/// <c>url</c>, <c>key</c>, <c>model</c>, <c>max_input_tokens</c>, <c>max_output_tokens</c>) and a
/// <c>type</c> of <c>openai</c> or <c>anthropic</c>. A malformed line is skipped with a warning
/// naming the line, and the remaining lines still load in order. A missing, empty, whitespace-only,
/// or zero-valid-entry file is the silent offline default: an empty entry list, no dialog, and no
/// conversion failure. The file is only ever read; the app never creates or rewrites it.
/// </summary>
internal static class VoiceFixEnv
{
    internal const string FileName = ".env";

    internal static IReadOnlyList<VoiceFixEntry> Load(string appDirectory, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        string path = Path.Combine(appDirectory, FileName);
        if (!File.Exists(path))
            return Array.Empty<VoiceFixEntry>();

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke(
                $"voice-fix env {path}: could not be read ({ex.Message}); voice fix-up is offline.");
            return Array.Empty<VoiceFixEntry>();
        }

        var entries = new List<VoiceFixEntry>();
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0)
                continue;

            if (TryParse(line, out VoiceFixEntry? entry, out string problem))
            {
                entries.Add(entry);
                continue;
            }

            log?.Invoke($"voice-fix env {path}: line {index + 1}: {problem}; entry skipped.");
        }

        return entries;
    }

    private static bool TryParse(
        string line,
        [NotNullWhen(true)] out VoiceFixEntry? entry,
        out string problem)
    {
        entry = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            problem = $"not a JSON object ({ex.Message})";
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = "not a JSON object";
                return false;
            }

            if (!TryReadString(root, "name", out string name, out problem))
                return false;
            if (!TryReadType(root, out VoiceFixEntryType type, out problem))
                return false;
            if (!TryReadString(root, "url", out string url, out problem))
                return false;
            if (!TryReadString(root, "key", out string key, out problem))
                return false;
            if (!TryReadString(root, "model", out string model, out problem))
                return false;
            if (!TryReadTokens(root, "max_input_tokens", out int maxInputTokens, out problem))
                return false;
            if (!TryReadTokens(root, "max_output_tokens", out int maxOutputTokens, out problem))
                return false;

            JsonElement? temperature = null;
            if (root.TryGetProperty("temperature", out JsonElement temperatureElement))
            {
                if (temperatureElement.ValueKind != JsonValueKind.Number)
                {
                    problem = "field 'temperature' must be a number when present";
                    return false;
                }
                temperature = temperatureElement.Clone();
            }

            JsonElement? chatTemplateKwargs = null;
            if (root.TryGetProperty("chat_template_kwargs", out JsonElement kwargsElement))
            {
                if (kwargsElement.ValueKind != JsonValueKind.Object)
                {
                    problem = "field 'chat_template_kwargs' must be an object when present";
                    return false;
                }
                chatTemplateKwargs = kwargsElement.Clone();
            }

            // top_p is deliberately never read, even when the line carries it.
            entry = new VoiceFixEntry(
                name,
                type,
                url,
                key,
                model,
                maxInputTokens,
                maxOutputTokens,
                temperature,
                chatTemplateKwargs);
            problem = "";
            return true;
        }
    }

    private static bool TryReadType(
        JsonElement root,
        out VoiceFixEntryType type,
        out string problem)
    {
        type = default;
        if (!TryReadString(root, "type", out string text, out problem))
            return false;

        switch (text)
        {
            case "openai":
                type = VoiceFixEntryType.OpenAi;
                break;
            case "anthropic":
                type = VoiceFixEntryType.Anthropic;
                break;
            default:
                problem = $"field 'type' must be 'openai' or 'anthropic', not '{text}'";
                return false;
        }

        problem = "";
        return true;
    }

    private static bool TryReadString(
        JsonElement root,
        string field,
        out string value,
        out string problem)
    {
        value = "";
        if (!root.TryGetProperty(field, out JsonElement element))
        {
            problem = $"missing required field '{field}'";
            return false;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            problem = $"field '{field}' must be a string";
            return false;
        }

        value = element.GetString() ?? "";
        problem = "";
        return true;
    }

    private static bool TryReadTokens(
        JsonElement root,
        string field,
        out int value,
        out string problem)
    {
        value = 0;
        if (!root.TryGetProperty(field, out JsonElement element))
        {
            problem = $"missing required field '{field}'";
            return false;
        }
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out value))
        {
            value = 0;
            problem = $"field '{field}' must be an integer";
            return false;
        }

        problem = "";
        return true;
    }
}
