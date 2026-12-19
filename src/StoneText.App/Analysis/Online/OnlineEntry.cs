using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// One hand-edited credential line from the .env JSONL beside the executable, in failover order.
/// Only openai lines load; any other type is skipped at load so the wire never dispatches on it.
/// </summary>
public sealed record OnlineEntry(
    string Name,
    string Url,
    string Key,
    string Model,
    int MaxInputTokens,
    int MaxOutputTokens,
    double? Temperature,
    JsonElement? ChatTemplateKwargs,
    string? ReasoningEffort = null)
{
    /// <summary>The credential file name beside the executable; failures name it when no entry is usable.</summary>
    public const string FileName = ".env";

    /// <summary>
    /// Whether thinking is on for this entry. An explicit <c>enable_thinking: false</c> or a
    /// <c>none</c>/<c>off</c> reasoning effort turns thinking off. Otherwise an explicit
    /// <c>enable_thinking: true</c> or any other non-empty reasoning effort turns thinking on.
    /// </summary>
    public bool ThinkingEnabled
    {
        get
        {
            bool? enableThinking = null;
            if (ChatTemplateKwargs is { } kwargs
                && kwargs.ValueKind == JsonValueKind.Object
                && kwargs.TryGetProperty("enable_thinking", out JsonElement flag)
                && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                enableThinking = flag.GetBoolean();
            }

            string? effort = string.IsNullOrWhiteSpace(ReasoningEffort) ? null : ReasoningEffort.Trim();
            bool effortDisabled = effort is not null
                && (string.Equals(effort, "none", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(effort, "off", StringComparison.OrdinalIgnoreCase));
            if (enableThinking == false || effortDisabled)
            {
                return false;
            }

            return enableThinking == true || effort is not null;
        }
    }

    /// <summary>
    /// Loads the entries in line order. A missing or unreadable file is the empty list and a
    /// malformed line is skipped, so a broken hand edit disables online instead of failing startup.
    /// </summary>
    public static IReadOnlyList<OnlineEntry> Load(string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        string path = Path.Combine(appDirectory, FileName);
        if (!File.Exists(path))
        {
            return [];
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var entries = new List<OnlineEntry>();
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (TryParse(line, out OnlineEntry? entry))
            {
                entries.Add(entry);
            }
        }
        return entries;
    }

    private static bool TryParse(string line, [NotNullWhen(true)] out OnlineEntry? entry)
    {
        entry = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (!TryReadString(root, "name", out string name))
            {
                return false;
            }
            if (!TryReadString(root, "type", out string type) || type != "openai")
            {
                return false;
            }
            if (!TryReadString(root, "url", out string url))
            {
                return false;
            }
            if (!TryReadString(root, "key", out string key))
            {
                return false;
            }
            if (!TryReadString(root, "model", out string model))
            {
                return false;
            }
            if (!TryReadTokens(root, "max_input_tokens", out int maxInputTokens))
            {
                return false;
            }
            if (!TryReadTokens(root, "max_output_tokens", out int maxOutputTokens))
            {
                return false;
            }

            double? temperature = null;
            if (root.TryGetProperty("temperature", out JsonElement temperatureElement))
            {
                if (temperatureElement.ValueKind != JsonValueKind.Number)
                {
                    return false;
                }
                temperature = temperatureElement.GetDouble();
            }

            string? reasoningEffort = null;
            if (root.TryGetProperty("reasoning_effort", out JsonElement effortElement))
            {
                if (effortElement.ValueKind != JsonValueKind.String)
                {
                    return false;
                }
                string? trimmed = effortElement.GetString()?.Trim();
                reasoningEffort = string.IsNullOrEmpty(trimmed) ? null : trimmed;
            }

            JsonElement? chatTemplateKwargs = null;
            if (root.TryGetProperty("chat_template_kwargs", out JsonElement kwargsElement))
            {
                if (kwargsElement.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }
                chatTemplateKwargs = kwargsElement.Clone();
            }

            entry = new OnlineEntry(
                name,
                url,
                key,
                model,
                maxInputTokens,
                maxOutputTokens,
                temperature,
                chatTemplateKwargs,
                reasoningEffort);
            return true;
        }
    }

    private static bool TryReadString(JsonElement root, string field, out string value)
    {
        value = "";
        if (!root.TryGetProperty(field, out JsonElement element)
            || element.ValueKind != JsonValueKind.String
            || element.GetString() is not { } text)
        {
            return false;
        }
        value = text;
        return true;
    }

    private static bool TryReadTokens(JsonElement root, string field, out int value)
    {
        value = 0;
        return root.TryGetProperty(field, out JsonElement element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }
}
