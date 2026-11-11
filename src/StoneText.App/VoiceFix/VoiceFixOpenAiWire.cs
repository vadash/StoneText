using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>
/// OpenAI-compatible chat completions: Bearer auth, system and user string messages, the
/// <c>response_format</c> json-schema envelope on the schema rung, and the OpenAI error envelope.
/// </summary>
internal sealed class VoiceFixOpenAiWire : VoiceFixWire
{
    internal override HttpRequestMessage Request(
        VoiceFixEntry entry,
        VoiceFixRung rung,
        VoiceFixTokenField tokenField,
        string systemPrefix,
        string userBlock)
    {
        HttpRequestMessage request = CreateRequest(
            entry,
            JsonContent(writer => WriteBody(writer, entry, rung, tokenField, systemPrefix, userBlock)));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", entry.Key);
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
            return new VoiceFixWireResponse(
                status,
                null,
                new VoiceFixWireError(
                    StringOrNull(error, "type"),
                    ErrorCode(error),
                    StringOrNull(error, "message")));
        }
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("choices", out JsonElement choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return Malformed(status, "the response body has no choices[0]");
        }
        JsonElement choice = choices[0];
        if (choice.ValueKind != JsonValueKind.Object
            || !choice.TryGetProperty("message", out JsonElement message)
            || message.ValueKind != JsonValueKind.Object)
        {
            return Malformed(status, "the response body has no message");
        }
        string? finish = StringOrNull(choice, "finish_reason");
        string? refusal = StringOrNull(message, "refusal");
        JsonElement usage = root.TryGetProperty("usage", out JsonElement value) ? value : default;
        var reply = new VoiceFixWireReply(
            StringOrNull(message, "content") ?? "",
            finish,
            !string.IsNullOrEmpty(refusal) || string.Equals(finish, "content_filter", StringComparison.Ordinal),
            IntOrZero(usage, "prompt_tokens"),
            IntOrZero(usage, "completion_tokens"),
            0,
            StringOrNull(root, "model"));
        return new VoiceFixWireResponse(status, reply, null);
    }

    private static void WriteBody(
        Utf8JsonWriter writer,
        VoiceFixEntry entry,
        VoiceFixRung rung,
        VoiceFixTokenField tokenField,
        string systemPrefix,
        string userBlock)
    {
        writer.WriteStartObject();
        writer.WriteString("model", entry.Model);
        writer.WriteStartArray("messages");
        writer.WriteStartObject();
        writer.WriteString("role", "system");
        writer.WriteString("content", systemPrefix);
        writer.WriteEndObject();
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WriteString("content", userBlock);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteNumber(
            tokenField == VoiceFixTokenField.MaxCompletionTokens
                ? "max_completion_tokens"
                : "max_tokens",
            entry.MaxOutputTokens);
        if (rung == VoiceFixRung.Schema)
        {
            writer.WriteStartObject("response_format");
            writer.WriteString("type", "json_schema");
            writer.WriteStartObject("json_schema");
            writer.WriteString("name", VoiceFixSchema.Name);
            writer.WriteBoolean("strict", true);
            writer.WritePropertyName("schema");
            VoiceFixSchema.Write(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        if (entry.Temperature is { } temperature)
        {
            writer.WritePropertyName("temperature");
            temperature.WriteTo(writer);
        }
        if (entry.ChatTemplateKwargs is { } kwargs)
        {
            writer.WritePropertyName("chat_template_kwargs");
            kwargs.WriteTo(writer);
        }
        writer.WriteEndObject();
    }

    private static string? ErrorCode(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object
            || !error.TryGetProperty("code", out JsonElement code))
        {
            return null;
        }
        return code.ValueKind switch
        {
            JsonValueKind.String => code.GetString(),
            JsonValueKind.Number => code.GetRawText(),
            _ => null,
        };
    }
}
