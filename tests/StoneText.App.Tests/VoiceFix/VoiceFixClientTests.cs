using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixClientTests
{
    private const string PromptOnlyNote =
        "\nReply schema: {\"corrections\": [{\"i\": int passage number, \"code\": str character id}]}";

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Authorization, string Body)> Requests { get; } = [];

        private readonly Queue<string> _responses;

        public ScriptedHandler(params string[] responses) => _responses = new Queue<string>(responses);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            string agent = request.Headers.TryGetValues("User-Agent", out var values)
                ? string.Join(" ", values)
                : "";
            Requests.Add((request.Method, request.RequestUri!.OriginalString, agent, body));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responses.Dequeue(), Encoding.UTF8, "application/json"),
            };
        }
    }

    private static VoiceFixEntry Entry() => new(
        "primary",
        VoiceFixEntryType.OpenAi,
        "https://llm.example.com/v1/chat/completions?x=1",
        "test-key",
        "model-x",
        16000,
        8000,
        JsonDocument.Parse("0.0").RootElement,
        JsonDocument.Parse("{\"enable_thinking\": false}").RootElement);

    private static string OpenAiReply(string content, string finishReason) =>
        "{\"choices\":[{\"message\":{\"content\":"
        + JsonSerializer.Serialize(content)
        + "},\"finish_reason\":\"" + finishReason + "\"}],"
        + "\"usage\":{\"prompt_tokens\":120,\"completion_tokens\":3,\"total_tokens\":123}}";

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

    [Fact]
    public async Task Single_block_posts_the_verbatim_url_with_the_exact_openai_shape()
    {
        var handler = new ScriptedHandler(OpenAiReply("[]", "stop"));
        using var http = new HttpClient(handler);
        var client = new VoiceFixClient(http);
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        string prefix = VoiceFixPrompt.BuildSystemPrefix(rows);
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        VoiceFixOutcome outcome = await client.FixBlockAsync(
            Entry(), prefix, block, new HashSet<string>(["3", "12"]),
            "chapter 1", null, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal("stop", outcome.FinishReason);
        Assert.Equal(120, outcome.PromptTokens);
        Assert.Equal(1, outcome.Attempts);
        Assert.Single(handler.Requests);
        (HttpMethod method, string url, string? agent, string body) = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://llm.example.com/v1/chat/completions?x=1", url);
        Assert.Contains("Mozilla", agent, StringComparison.Ordinal);
        using JsonDocument sent = JsonDocument.Parse(body);
        JsonElement root = sent.RootElement;
        Assert.Equal("model-x", root.GetProperty("model").GetString());
        Assert.Equal(8000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(2, root.GetProperty("messages").GetArrayLength());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal(prefix, root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("user", root.GetProperty("messages")[1].GetProperty("role").GetString());
        Assert.Equal(block.Text, root.GetProperty("messages")[1].GetProperty("content").GetString());
        JsonElement format = root.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("voice_corrections", format.GetProperty("json_schema").GetProperty("name").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal(JsonValueKind.Object, format.GetProperty("json_schema").GetProperty("schema").ValueKind);
        Assert.Equal("0.0", root.GetProperty("temperature").GetRawText());
        Assert.False(root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.DoesNotContain("top_p", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Single_block_corrects_a_misattributed_speaker_through_one_entry()
    {
        var handler = new ScriptedHandler(OpenAiReply("""[{"i": 1, "code": "12"}]""", "stop"));
        using var http = new HttpClient(handler);
        var client = new VoiceFixClient(http);
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        string prefix = VoiceFixPrompt.BuildSystemPrefix(rows);
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);
        var log = new List<string>();

        VoiceFixOutcome outcome = await client.FixBlockAsync(
            Entry(), prefix, block, new HashSet<string>(["3", "12"]),
            "chapter 1", log.Add, CancellationToken.None);

        Assert.Equal([new VoiceFixCorrection(1, "12")], outcome.Corrections);
    }

    [Fact]
    public async Task Schema_rung_degenerate_downgrades_once_to_prompt_only()
    {
        var handler = new ScriptedHandler(
            OpenAiReply("All good, no changes needed.", "stop"),
            OpenAiReply("[]", "stop"));
        using var http = new HttpClient(handler);
        var client = new VoiceFixClient(http);
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        string prefix = VoiceFixPrompt.BuildSystemPrefix(rows);
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);
        var log = new List<string>();

        VoiceFixOutcome outcome = await client.FixBlockAsync(
            Entry(), prefix, block, new HashSet<string>(["3", "12"]),
            "chapter 1", log.Add, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, handler.Requests.Count);
        using JsonDocument second = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.False(second.RootElement.TryGetProperty("response_format", out _));
        Assert.Equal(
            prefix + PromptOnlyNote,
            second.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Contains(log, line => line.Contains("degenerate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Prompt_only_degenerate_retries_once_then_surfaces_a_named_error()
    {
        var handler = new ScriptedHandler(
            OpenAiReply("no array here", "stop"),
            OpenAiReply("still prose", "stop"),
            OpenAiReply("more prose", "stop"));
        using var http = new HttpClient(handler);
        var client = new VoiceFixClient(http);
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        string prefix = VoiceFixPrompt.BuildSystemPrefix(rows);
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            client.FixBlockAsync(
                Entry(), prefix, block, new HashSet<string>(["3", "12"]),
                "chapter 1", null, CancellationToken.None));

        Assert.Equal(3, handler.Requests.Count);
        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("chapter 1", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_only_reply_is_degenerate_and_fails_after_the_ladder()
    {
        var handler = new ScriptedHandler(
            OpenAiReply("""[{"i": 0, "code": "Tom"}]""", "stop"),
            OpenAiReply("""[{"i": 9, "code": "3"}]""", "stop"),
            OpenAiReply("still prose", "stop"));
        using var http = new HttpClient(handler);
        var client = new VoiceFixClient(http);
        (Chapter chapter, AnalysisResult analysis, IReadOnlyList<CharacterReview> rows) = Book();
        string prefix = VoiceFixPrompt.BuildSystemPrefix(rows);
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            client.FixBlockAsync(
                Entry(), prefix, block, new HashSet<string>(["3", "12"]),
                "chapter 1", null, CancellationToken.None));

        Assert.Equal(3, handler.Requests.Count);
        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
    }
}
