using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>
/// Native Anthropic Messages: <c>x-api-key</c> plus a pinned version header, one cached system
/// block, one user text block, and <c>output_config</c> for structured output. Thinking, prompt
/// templates, and OpenAI-only fields are never sent.
/// </summary>
internal sealed class VoiceFixAnthropicWire : VoiceFixWire
{
    internal const string Version = "2026-10-21";

    internal override HttpRequestMessage Request(
        VoiceFixEntry entry,
        VoiceFixRung rung,
        VoiceFixTokenField tokenField,
        string systemPrefix,
        string userBlock)
    {
        HttpRequestMessage request = CreateRequest(
            entry,
            JsonContent(writer => WriteBody(writer, entry, rung, systemPrefix, userBlock)));
        request.Headers.TryAddWithoutValidation("x-api-key", entry.Key);
        request.Headers.TryAddWithoutValidation("anthropic-version", Version);
        return request;
    }

    internal override VoiceFixWireResponse Read(HttpStatusCode status, string payload)
    {
        if (!TryParse(payload, out JsonElement root))
        {
            return Malformed(status, "the response body is not JSON");
        }
        if ((int)status is < 200 or >= 300)
        {
            JsonElement error = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out JsonElement envelope)
                    ? envelope
                    : default;
            JsonElement details = error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("details", out JsonElement value)
                    ? value
                    : default;
            return new VoiceFixWireResponse(
                status,
                null,
                new VoiceFixWireError(
                    StringOrNull(error, "type") ?? StringOrNull(root, "type"),
                    StringOrNull(details, "error_code"),
                    StringOrNull(error, "message")));
        }
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("content", out JsonElement blocks)
            || blocks.ValueKind != JsonValueKind.Array)
        {
            return Malformed(status, "the response body has no content");
        }
        var texts = new List<string>();
        foreach (JsonElement block in blocks.EnumerateArray())
        {
            if (string.Equals(StringOrNull(block, "type"), "text", StringComparison.Ordinal))
            {
                texts.Add(StringOrNull(block, "text") ?? "");
            }
        }
        string? stop = StringOrNull(root, "stop_reason");
        JsonElement usage = root.TryGetProperty("usage", out JsonElement reported) ? reported : default;
        var reply = new VoiceFixWireReply(
            string.Concat(texts),
            stop,
            string.Equals(stop, "refusal", StringComparison.Ordinal),
            IntOrZero(usage, "input_tokens"),
            IntOrZero(usage, "output_tokens"),
            IntOrZero(usage, "cache_read_input_tokens"),
            StringOrNull(root, "model"));
        return new VoiceFixWireResponse(status, reply, null);
    }

    private static void WriteBody(
        Utf8JsonWriter writer,
        VoiceFixEntry entry,
        VoiceFixRung rung,
        string systemPrefix,
        string userBlock)
    {
        writer.WriteStartObject();
        writer.WriteString("model", entry.Model);
        writer.WriteNumber("max_tokens", entry.MaxOutputTokens);
        writer.WriteStartArray("system");
        writer.WriteStartObject();
        writer.WriteString("type", "text");
        writer.WriteString("text", systemPrefix);
        writer.WriteStartObject("cache_control");
        writer.WriteString("type", "ephemeral");
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteStartArray("messages");
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WriteStartArray("content");
        writer.WriteStartObject();
        writer.WriteString("type", "text");
        writer.WriteString("text", userBlock);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteStartObject("output_config");
        if (rung == VoiceFixRung.Schema)
        {
            writer.WriteStartObject("format");
            writer.WriteString("type", "json_schema");
            writer.WritePropertyName("schema");
            VoiceFixSchema.Write(writer);
            writer.WriteEndObject();
        }
        writer.WriteString("effort", "low");
        writer.WriteEndObject();
        if (entry.Temperature is { } temperature)
        {
            writer.WritePropertyName("temperature");
            temperature.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}
