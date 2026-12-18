using System.Text;
using System.Text.Json;

namespace StoneText.App.Analysis.Online;

public sealed partial class OnlineWireClient
{
    private static (string? Model, int InputTokens, int OutputTokens) ReadProbeMeta(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, 0, 0);
            }
            string? model = root.TryGetProperty("model", out JsonElement modelElement)
                && modelElement.ValueKind == JsonValueKind.String
                ? modelElement.GetString()
                : null;
            int inputTokens = 0;
            int outputTokens = 0;
            if (root.TryGetProperty("usage", out JsonElement usage)
                && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out JsonElement prompt)
                    && prompt.ValueKind == JsonValueKind.Number
                    && prompt.TryGetInt32(out int parsedPrompt))
                {
                    inputTokens = parsedPrompt;
                }
                if (usage.TryGetProperty("completion_tokens", out JsonElement completion)
                    && completion.ValueKind == JsonValueKind.Number
                    && completion.TryGetInt32(out int parsedCompletion))
                {
                    outputTokens = parsedCompletion;
                }
            }
            return (model, inputTokens, outputTokens);
        }
        catch (JsonException)
        {
            return (null, 0, 0);
        }
    }

    private static (string? Content, string? FailureReason) ReadContent(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return (null, "empty or truncated reply");
            }

            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object)
            {
                return (null, "empty or truncated reply");
            }
            if (IsLengthFinish(choice))
            {
                return (null, "length finish");
            }
            if (!choice.TryGetProperty("message", out JsonElement message)
                || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out JsonElement content)
                || content.ValueKind != JsonValueKind.String)
            {
                return (null, "empty or truncated reply");
            }

            string? text = content.GetString();
            return string.IsNullOrEmpty(text) ? (null, "empty or truncated reply") : (text, null);
        }
        catch (JsonException)
        {
            return (null, "malformed JSON reply");
        }
    }

    private static (string? Content, string? FailureReason) AggregateSse(string payload)
    {
        var builder = new StringBuilder();
        foreach (string raw in payload.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line["data:".Length..].Trim();
            if (data == "[DONE]")
            {
                break;
            }

            (DeltaKind kind, string? delta) = ReadDelta(data);
            if (kind == DeltaKind.LengthFinish)
            {
                return (null, "length finish");
            }
            if (kind == DeltaKind.Malformed)
            {
                return (null, "malformed stream reply");
            }
            if (kind == DeltaKind.Content && delta is not null)
            {
                builder.Append(delta);
            }
        }

        string content = builder.ToString();
        return content.Length == 0 ? (null, "empty or truncated reply") : (content, null);
    }

    private enum DeltaKind
    {
        None,
        Content,
        LengthFinish,
        Malformed,
    }

    private static (DeltaKind Kind, string? Delta) ReadDelta(string data)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array)
            {
                return (DeltaKind.Malformed, null);
            }
            if (choices.GetArrayLength() == 0)
            {
                return (DeltaKind.None, null);
            }

            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object)
            {
                return (DeltaKind.Malformed, null);
            }
            if (IsLengthFinish(choice))
            {
                return (DeltaKind.LengthFinish, null);
            }
            if (!choice.TryGetProperty("delta", out JsonElement delta))
            {
                return (DeltaKind.None, null);
            }
            if (delta.ValueKind != JsonValueKind.Object)
            {
                return (DeltaKind.Malformed, null);
            }
            if (!delta.TryGetProperty("content", out JsonElement content)
                || content.ValueKind == JsonValueKind.Null)
            {
                return (DeltaKind.None, null);
            }
            if (content.ValueKind != JsonValueKind.String)
            {
                return (DeltaKind.Malformed, null);
            }

            string? text = content.GetString();
            return string.IsNullOrEmpty(text) ? (DeltaKind.None, null) : (DeltaKind.Content, text);
        }
        catch (JsonException)
        {
            return (DeltaKind.Malformed, null);
        }
    }

    /// <summary>
    /// A length finish means the provider cut the reply at the token cap. The content is
    /// incomplete, so the call fails instead of parsing it into a partial answer.
    /// </summary>
    private static bool IsLengthFinish(JsonElement choice) =>
        choice.TryGetProperty("finish_reason", out JsonElement finish)
        && finish.ValueKind == JsonValueKind.String
        && string.Equals(finish.GetString(), "length", StringComparison.Ordinal);

    private static long? RetryAfterMs(Dictionary<string, string> headers)
    {
        if (headers.TryGetValue("retry-after-ms", out string? millisText)
            && long.TryParse(millisText, out long millis)
            && millis > 0)
        {
            return millis;
        }
        if (headers.TryGetValue("retry-after", out string? secondsText)
            && double.TryParse(
                secondsText,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out double seconds)
            && seconds > 0)
        {
            return (long)(seconds * 1000);
        }
        return null;
    }
}
