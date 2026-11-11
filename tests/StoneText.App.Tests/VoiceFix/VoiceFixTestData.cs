using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

internal static class VoiceFixTestData
{
    internal const string OpenAiUrl = "https://llm.example.com/v1/chat/completions?x=1";
    internal const string AnthropicUrl = "https://api.anthropic.com/v1/messages?beta=1";

    internal static VoiceFixEntry OpenAiEntry(
        string? temperature = "0.0",
        string? chatTemplateKwargs = "{\"enable_thinking\": false}") =>
        new(
            "primary",
            VoiceFixEntryType.OpenAi,
            OpenAiUrl,
            "test-key",
            "model-x",
            16000,
            8000,
            Json(temperature),
            Json(chatTemplateKwargs));

    internal static VoiceFixEntry AnthropicEntry(
        string? temperature = null,
        string? chatTemplateKwargs = null) =>
        new(
            "backup",
            VoiceFixEntryType.Anthropic,
            AnthropicUrl,
            "anthropic-key",
            "claude-x",
            32000,
            4000,
            Json(temperature),
            Json(chatTemplateKwargs));

    internal static (string Prefix, VoiceFixUserBlock Block, IReadOnlySet<string> Roster) Plan()
    {
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        return (
            VoiceFixPrompt.BuildSystemPrefix(rows),
            VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis),
            new HashSet<string>(["3", "12"]));
    }

    internal static string OpenAiReply(
        string? content,
        string? finishReason = "stop",
        string? refusal = null,
        int promptTokens = 120,
        int completionTokens = 3,
        string? model = null) =>
        JsonSerializer.Serialize(new
        {
            model,
            choices = new[]
            {
                new
                {
                    message = new { content, refusal },
                    finish_reason = finishReason,
                },
            },
            usage = new
            {
                prompt_tokens = promptTokens,
                completion_tokens = completionTokens,
                total_tokens = promptTokens + completionTokens,
            },
        });

    internal static string OpenAiError(string type, string code, string message) =>
        JsonSerializer.Serialize(new { error = new { type, code, message } });

    internal static string AnthropicReply(
        string text,
        string stopReason = "end_turn",
        int inputTokens = 90,
        int outputTokens = 5,
        int cacheReadTokens = 0) =>
        AnthropicReply([text], stopReason, inputTokens, outputTokens, cacheReadTokens);

    internal static string AnthropicReply(
        string[] texts,
        string stopReason = "end_turn",
        int inputTokens = 90,
        int outputTokens = 5,
        int cacheReadTokens = 0) =>
        JsonSerializer.Serialize(new
        {
            content = texts.Select(text => new { type = "text", text }).ToArray(),
            stop_reason = stopReason,
            usage = new
            {
                input_tokens = inputTokens,
                output_tokens = outputTokens,
                cache_read_input_tokens = cacheReadTokens,
            },
        });

    internal static string AnthropicError(string type, string message, string? errorCode = null) =>
        JsonSerializer.Serialize(new
        {
            type = "error",
            error = new
            {
                type,
                message,
                details = errorCode is null ? null : new { error_code = errorCode },
            },
        });

    internal static void AssertStrictSchema(JsonElement schema)
    {
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(
            ["corrections"],
            schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()!).ToArray());
        JsonElement corrections = schema.GetProperty("properties").GetProperty("corrections");
        Assert.Equal("array", corrections.GetProperty("type").GetString());
        JsonElement items = corrections.GetProperty("items");
        Assert.Equal("object", items.GetProperty("type").GetString());
        Assert.False(items.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(
            ["i", "code"],
            items.GetProperty("required").EnumerateArray().Select(value => value.GetString()!).ToArray());
        JsonElement properties = items.GetProperty("properties");
        Assert.Equal(2, properties.EnumerateObject().Count());
        Assert.Equal("integer", properties.GetProperty("i").GetProperty("type").GetString());
        Assert.Equal("string", properties.GetProperty("code").GetProperty("type").GetString());
    }

    private static JsonElement? Json(string? json) =>
        json is null ? null : JsonDocument.Parse(json).RootElement;

    private static (Chapter Chapter, AnalysisResult Analysis, IReadOnlyList<CharacterReview> Rows) Book()
    {
        const string text = "Tom said, \"Hello there.\" Anna answered, \"I am fine.\"";
        var chapter = new Chapter(0, "Text/ch01.xhtml", text, "Arrival");
        (int, int) first = SpanOf(text, "\"Hello there.\"");
        (int, int) second = SpanOf(text, "\"I am fine.\"");
        var rows = new List<CharacterReview>
        {
            new("3", "Tom", 1, [], [], [new SourceSpan(0, "Text/ch01.xhtml", first.Item1, first.Item2)], ["3"],
                new Dictionary<string, IReadOnlyDictionary<string, int>>(),
                new Dictionary<string, CastingPreference>()),
            new("12", "Anna", 1, [], [], [new SourceSpan(0, "Text/ch01.xhtml", second.Item1, second.Item2)], ["12"],
                new Dictionary<string, IReadOnlyDictionary<string, int>>(),
                new Dictionary<string, CastingPreference>()),
        };
        var payload = new
        {
            characters = new[]
            {
                new
                {
                    character_id = "3",
                    display_name = "Tom",
                    passage_count = 1,
                    aliases = Array.Empty<string>(),
                    samples = Array.Empty<string>(),
                    spans = new[] { new { spine_index = 0, source_href = "Text/ch01.xhtml", char_start = first.Item1, char_end = first.Item2 } },
                    pronouns = new Dictionary<string, int>(),
                },
                new
                {
                    character_id = "12",
                    display_name = "Anna",
                    passage_count = 1,
                    aliases = Array.Empty<string>(),
                    samples = Array.Empty<string>(),
                    spans = new[] { new { spine_index = 0, source_href = "Text/ch01.xhtml", char_start = second.Item1, char_end = second.Item2 } },
                    pronouns = new Dictionary<string, int>(),
                },
            },
            unknown_spans = Array.Empty<object>(),
        };
        AnalysisResult analysis = AnalysisResult.FromJson(JsonSerializer.Serialize(payload), "voice-fix-test");
        return (chapter, analysis, rows);
    }

    private static (int, int) SpanOf(string text, string slice)
    {
        int start = text.IndexOf(slice, StringComparison.Ordinal);
        return (start, start + slice.Length);
    }
}
