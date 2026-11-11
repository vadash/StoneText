using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>
/// The wire adapter an entry dispatches to. The env line's <c>type</c> is the only dispatch key;
/// the model name and the URL never choose the contract.
/// </summary>
internal enum VoiceFixEntryType
{
    OpenAi,
    Anthropic,
}

internal sealed record VoiceFixEntry(
    string Name,
    VoiceFixEntryType Type,
    string Url,
    string Key,
    string Model,
    int MaxInputTokens,
    int MaxOutputTokens,
    JsonElement? Temperature,
    JsonElement? ChatTemplateKwargs);

internal sealed record VoiceFixOutcome(
    IReadOnlyList<VoiceFixCorrection> Corrections,
    string? FinishReason,
    int PromptTokens,
    int CompletionTokens,
    int Attempts);

internal sealed class VoiceFixFailedException(string message) : Exception(message);

internal sealed class VoiceFixClient
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string PromptOnlyNote =
        "\nReply schema: {\"corrections\": [{\"i\": int passage number, \"code\": str character id}]}";

    private readonly HttpClient _http;

    public VoiceFixClient(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    public async Task<VoiceFixOutcome> FixBlockAsync(
        VoiceFixEntry entry,
        string systemPrefix,
        VoiceFixUserBlock block,
        IReadOnlySet<string> roster,
        string blockName,
        Action<string>? log,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(systemPrefix);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(blockName);

        Action<string> report = log ?? (_ => { });

        (VoiceFixValidation Schema, VoiceFixAttemptResponse SchemaResponse) = await AttemptAsync(
            entry, systemPrefix, block, roster, blockName, report, structured: true, cancellation);
        int attempts = 1;
        if (!Schema.IsDegenerate)
        {
            return Outcome(Schema, SchemaResponse, attempts);
        }
        report($"voice-fix block '{blockName}': degenerate reason=schema rung failed, downgrading to prompt-only");

        (VoiceFixValidation PromptOnly, VoiceFixAttemptResponse PromptResponse) = await AttemptAsync(
            entry, systemPrefix + PromptOnlyNote, block, roster, blockName, report, structured: false, cancellation);
        attempts++;
        if (!PromptOnly.IsDegenerate)
        {
            return Outcome(PromptOnly, PromptResponse, attempts);
        }

        (VoiceFixValidation Retry, VoiceFixAttemptResponse RetryResponse) = await AttemptAsync(
            entry, systemPrefix + PromptOnlyNote, block, roster, blockName, report, structured: false, cancellation);
        attempts++;
        if (!Retry.IsDegenerate)
        {
            return Outcome(Retry, RetryResponse, attempts);
        }
        throw new VoiceFixFailedException(
            $"Voice fix failed for entry '{entry.Name}' block '{blockName}': no parseable correction after one schema, one prompt-only, and one fresh-sample attempt.");
    }

    private static VoiceFixOutcome Outcome(
        VoiceFixValidation validation,
        VoiceFixAttemptResponse response,
        int attempts) =>
        new(
            validation.Corrections,
            response.FinishReason,
            response.PromptTokens,
            response.CompletionTokens,
            attempts);

    private sealed record VoiceFixAttemptResponse(string Content, string? FinishReason, int PromptTokens, int CompletionTokens);

    private async Task<(VoiceFixValidation Validation, VoiceFixAttemptResponse Response)> AttemptAsync(
        VoiceFixEntry entry,
        string system,
        VoiceFixUserBlock block,
        IReadOnlySet<string> roster,
        string blockName,
        Action<string> log,
        bool structured,
        CancellationToken cancellation)
    {
        JsonElement body = structured ? StructuredBody(entry, system, block.Text) : PromptOnlyBody(entry, system, block.Text);
        using var request = new HttpRequestMessage(HttpMethod.Post, entry.Url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", entry.Key);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

        using HttpResponseMessage response = await _http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        string payload = await response.Content.ReadAsStringAsync(cancellation);
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        JsonElement choice = root.GetProperty("choices")[0];
        JsonElement message = choice.GetProperty("message");
        string content = message.TryGetProperty("content", out JsonElement contentElement)
            && contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString() ?? ""
            : "";
        if (content.Length == 0
            && message.TryGetProperty("refusal", out JsonElement refusal)
            && refusal.ValueKind == JsonValueKind.String)
        {
            content = refusal.GetString() ?? "";
        }
        string? finish = choice.TryGetProperty("finish_reason", out JsonElement finishElement)
            && finishElement.ValueKind == JsonValueKind.String
            ? finishElement.GetString()
            : null;
        int promptTokens = 0;
        int completionTokens = 0;
        if (root.TryGetProperty("usage", out JsonElement usage))
        {
            promptTokens = ReadToken(usage, "prompt_tokens");
            completionTokens = ReadToken(usage, "completion_tokens");
        }
        var attempt = new VoiceFixAttemptResponse(content, finish, promptTokens, completionTokens);
        return (VoiceFixReply.Validate(content, finish, block.Passages, roster, blockName, log), attempt);
    }
    private static int ReadToken(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int tokens)
            ? tokens
            : 0;

    private static JsonElement StructuredBody(VoiceFixEntry entry, string system, string user)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("model", entry.Model);
            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "system");
            writer.WriteString("content", system);
            writer.WriteEndObject();
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", user);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteNumber("max_tokens", entry.MaxOutputTokens);
            writer.WriteStartObject("response_format");
            writer.WriteString("type", "json_schema");
            writer.WriteStartObject("json_schema");
            writer.WriteString("name", "voice_corrections");
            writer.WriteBoolean("strict", true);
            writer.WriteStartObject("schema");
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            WriteOptional(entry, writer);
            writer.WriteEndObject();
        }
        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    private static JsonElement PromptOnlyBody(VoiceFixEntry entry, string system, string user)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("model", entry.Model);
            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "system");
            writer.WriteString("content", system);
            writer.WriteEndObject();
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", user);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteNumber("max_tokens", entry.MaxOutputTokens);
            WriteOptional(entry, writer);
            writer.WriteEndObject();
        }
        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    private static void WriteOptional(VoiceFixEntry entry, Utf8JsonWriter writer)
    {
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
    }
}
