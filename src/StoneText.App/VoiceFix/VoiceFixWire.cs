using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>Which structured-output field the current request carries, if any.</summary>
internal enum VoiceFixRung
{
    Schema,
    PromptOnly,
}

/// <summary>The OpenAI token-limit field name, which changes once on a 400 naming it.</summary>
internal enum VoiceFixTokenField
{
    MaxTokens,
    MaxCompletionTokens,
}

/// <summary>
/// The client-facing reply shape: joined text, the provider stop reason, the refusal flag, the
/// reported usage, and the model name the response itself reports. Usage is logged for calibration
/// and never drives a retry decision.
/// </summary>
internal sealed record VoiceFixWireReply(
    string Content,
    string? FinishReason,
    bool IsRefusal,
    int PromptTokens,
    int CompletionTokens,
    int CacheReadTokens,
    string? Model = null);

/// <summary>
/// A provider error envelope flattened to the fields classification reads. A body that is not JSON
/// leaves the fields null, so the HTTP status alone classifies it.
/// </summary>
internal sealed record VoiceFixWireError(string? Type, string? Code, string? Message);

internal sealed record VoiceFixWireResponse(
    HttpStatusCode Status,
    VoiceFixWireReply? Reply,
    VoiceFixWireError? Error)
{
    internal TimeSpan? RetryAfter { get; init; }

    internal bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
/// One provider's request serialization, headers, response reading, and error envelope. The entry
/// type is the only dispatch key; no shared superset DTO exists because the two envelopes differ.
/// </summary>
internal abstract class VoiceFixWire
{
    internal const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    internal abstract HttpRequestMessage Request(
        VoiceFixEntry entry,
        VoiceFixRung rung,
        VoiceFixTokenField tokenField,
        string systemPrefix,
        string userBlock);

    internal abstract VoiceFixWireResponse Read(HttpStatusCode status, string payload);

    protected static StringContent JsonContent(Action<Utf8JsonWriter> writeBody)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writeBody(writer);
        }
        return new StringContent(Encoding.UTF8.GetString(stream.ToArray()), Encoding.UTF8, "application/json");
    }

    protected static HttpRequestMessage CreateRequest(VoiceFixEntry entry, StringContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, entry.Url) { Content = content };
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        return request;
    }

    protected static bool TryParse(string payload, out JsonElement root)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            root = default;
            return false;
        }
    }

    protected static string? StringOrNull(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    protected static int IntOrZero(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int number)
            ? number
            : 0;

    protected static VoiceFixWireResponse Malformed(HttpStatusCode status, string problem) =>
        new(status, null, new VoiceFixWireError(null, null, problem));
}

/// <summary>
/// The strict correction schema shared by both transports: an array of objects, because a dynamic
/// <c>{i: code}</c> map cannot be expressed with <c>additionalProperties: false</c>.
/// </summary>
internal static class VoiceFixSchema
{
    internal const string Name = "voice_corrections";

    internal static void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "object");
        writer.WriteStartArray("required");
        writer.WriteStringValue("corrections");
        writer.WriteEndArray();
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteStartObject("properties");
        writer.WriteStartObject("corrections");
        writer.WriteString("type", "array");
        writer.WriteStartObject("items");
        writer.WriteString("type", "object");
        writer.WriteStartArray("required");
        writer.WriteStringValue("i");
        writer.WriteStringValue("code");
        writer.WriteEndArray();
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteStartObject("properties");
        writer.WriteStartObject("i");
        writer.WriteString("type", "integer");
        writer.WriteEndObject();
        writer.WriteStartObject("code");
        writer.WriteString("type", "string");
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
