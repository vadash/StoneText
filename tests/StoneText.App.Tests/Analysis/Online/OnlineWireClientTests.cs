using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Serilog.Events;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The online wire at the transport seam: OpenAI-compatible bodies, SSE aggregation, round-robin
/// entry starts with per-entry 429 cooldowns and gate slots, failover across cooling, busy, and
/// terminal entries, jittered exponential backoff capped at 15 minutes, the concurrency cap, and
/// cancellation propagation.
/// </summary>
public sealed class OnlineWireClientTests
{
    private static readonly IReadOnlyList<OnlinePromptMessage> Messages =
    [
        new("system", "Extract the characters."),
        new("user", "Block text."),
    ];

    [Fact]
    public async Task Non_streaming_success_returns_content_and_posts_the_openai_body()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("raw-text")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")]);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("raw-text", result);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("https://llm.example.com/v1/chat/completions", request.Url);
        Assert.Equal("Bearer key-primary", request.Authorization);
        using JsonDocument body = JsonDocument.Parse(request.Body);
        JsonElement root = body.RootElement;
        Assert.Equal("model-x", root.GetProperty("model").GetString());
        Assert.Equal(8000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.5, root.GetProperty("temperature").GetDouble());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        JsonElement messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("Extract the characters.", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("Block text.", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Call_site_temperature_overrides_the_entry_default()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary", temperature: 0.2)]);

        await client.ChatAsync(Messages, "extract-0", 0.9, false, CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.Equal(0.9, body.RootElement.GetProperty("temperature").GetDouble());
    }

    [Fact]
    public async Task Reasoning_effort_is_sent_in_the_body_and_enables_thinking()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("primary", kwargsJson: null, reasoningEffort: "high")]);

        await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.True(client.ThinkingEnabled);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.Equal("high", body.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task Absent_reasoning_effort_is_omitted_and_thinking_stays_off()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")]);

        await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.False(client.ThinkingEnabled);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.False(body.RootElement.TryGetProperty("reasoning_effort", out _));
    }

    [Fact]
    public void Thinking_enabled_needs_every_entry_thinking_and_at_least_one_entry()
    {
        using var http = new HttpClient(new ScriptedHandler());
        using OnlineWireClient mixed = Client(
            http,
            [
                Entry("thinking", kwargsJson: null, reasoningEffort: "high"),
                Entry("plain"),
            ]);
        using OnlineWireClient empty = Client(http, []);

        Assert.False(mixed.ThinkingEnabled);
        Assert.False(empty.ThinkingEnabled);
    }

    [Fact]
    public void Online_options_default_to_streaming()
    {
        Assert.True(new OnlineAnalysisOptions("app", 1).Streaming);
    }

    [Fact]
    public async Task Trailing_chat_completions_is_not_doubled()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("primary", url: "https://llm.example.com/v1/chat/completions/")]);

        await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal(
            "https://llm.example.com/v1/chat/completions",
            Assert.Single(handler.Requests).Url);
    }

    [Fact]
    public async Task Streaming_aggregates_delta_payloads_until_done()
    {
        string sse =
            "data: " + DeltaBody("Hel") + "\n\n"
            + "data: " + DeltaBody("lo") + "\n"
            + "data: [DONE]\n";
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, sse));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")]);

        string result = await client.ChatAsync(Messages, "extract-0", null, true, CancellationToken.None);

        Assert.Equal("Hello", result);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Streaming_skips_content_less_chunks_and_concatenates_content()
    {
        string sse =
            "data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { role = "assistant" } } },
            }) + "\n\n"
            + "data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { reasoning_content = "checking" } } },
            }) + "\n\n"
            + "data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { } } },
            }) + "\n\n"
            + "data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { content = (string?)null } } },
            }) + "\n\n"
            + "data: " + DeltaBody("Hel") + "\n"
            + "data: " + DeltaBody("lo") + "\n"
            + "data: " + JsonSerializer.Serialize(new
            {
                choices = Array.Empty<object>(),
                usage = new { prompt_tokens = 4, completion_tokens = 2 },
            }) + "\n"
            + "data: [DONE]\n";
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, sse));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")]);

        string result = await client.ChatAsync(Messages, "extract-0", null, true, CancellationToken.None);

        Assert.Equal("Hello", result);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Streaming_malformed_chunk_marks_the_entry_terminal_without_sleeps()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, "data: not-json\n\ndata: [DONE]\n"));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "extract-0", null, true, CancellationToken.None));

        Assert.Single(handler.Requests);
        Assert.Empty(time.Sleeps);
        Assert.Contains("extract-0", failure.Message, StringComparison.Ordinal);
        Assert.Contains("only", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Second_entry_failover_after_first_entry_500()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first", url: "https://one.example.com/v1"), Entry("second", url: "https://two.example.com/v1")]);

        string result = await client.ChatAsync(Messages, "merge-1", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://one.example.com/v1/chat/completions", handler.Requests[0].Url);
        Assert.Equal("Bearer key-first", handler.Requests[0].Authorization);
        Assert.Equal("https://two.example.com/v1/chat/completions", handler.Requests[1].Url);
        Assert.Equal("Bearer key-second", handler.Requests[1].Authorization);
    }

    [Fact]
    public void Constructor_logs_entry_names_and_models_without_the_key()
    {
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);
        string appDirectory = WorkPaths.NewCaseDirectory("online-wire-logs");
        using var logs = new LogCapture();

        using OnlineWireClient client = Client(
            http,
            [Entry("primary"), Entry("backup")],
            appDirectory: appDirectory);

        LogEvent start = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "OnlineEvent") == "wire-start");
        Assert.Equal(2, Number(start, "Entries"));
        Assert.Equal(4, Number(start, "Concurrency"));
        Assert.Equal(appDirectory, Text(start, "AppDirectory"));
        string line = start.RenderMessage();
        Assert.Contains("primary", line, StringComparison.Ordinal);
        Assert.Contains("backup", line, StringComparison.Ordinal);
        Assert.Contains("model-x", line, StringComparison.Ordinal);
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("key-primary", StringComparison.Ordinal));
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("Bearer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failover_logs_one_debug_naming_the_failed_entry()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        string appDirectory = WorkPaths.NewCaseDirectory("online-wire-failover-logs");
        using var logs = new LogCapture();
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            appDirectory: appDirectory);

        string result = await client.ChatAsync(Messages, "merge-1", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        LogEvent failover = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "OnlineEvent") == "entry-failover");
        Assert.Equal("first", Text(failover, "EntryName"));
        Assert.Equal("merge-1", Text(failover, "BlockName"));
        Assert.Contains("500", Text(failover, "Outcome"), StringComparison.Ordinal);
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("key-first", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://[invalid", "key-first")]
    [InlineData("https://one.example.com/v1", "bad\nkey")]
    public async Task Malformed_first_entry_fails_over_to_the_next_entry(string url, string key)
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: url, key: key),
                Entry("second", url: "https://two.example.com/v1"),
            ]);

        string result = await client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("https://two.example.com/v1/chat/completions", request.Url);
        Assert.Equal("Bearer key-second", request.Authorization);
    }

    [Fact]
    public async Task All_malformed_entries_throw_naming_block_and_entries()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: "http://[invalid"),
                Entry("second", key: "bad\nkey"),
            ],
            clock: time.Clock,
            delay: time.Delay);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None));

        Assert.Empty(handler.Requests);
        Assert.Empty(time.Sleeps);
        Assert.Contains("assign-0", failure.Message, StringComparison.Ordinal);
        Assert.Contains("first", failure.Message, StringComparison.Ordinal);
        Assert.Contains("second", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_entries_unauthorized_throw_without_sleeps()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.Unauthorized, ErrorBody("bad key", "invalid")),
            new ScriptedReply(HttpStatusCode.Unauthorized, ErrorBody("bad key", "invalid")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            clock: time.Clock,
            delay: time.Delay);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(time.Sleeps);
        Assert.Contains("assign-0", failure.Message, StringComparison.Ordinal);
        Assert.Contains("first", failure.Message, StringComparison.Ordinal);
        Assert.Contains("second", failure.Message, StringComparison.Ordinal);
        Assert.Contains("401", failure.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void Effective_max_input_tokens_is_the_minimum_across_entries()
    {
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first", maxInputTokens: 16000), Entry("second", maxInputTokens: 8000)]);

        Assert.Equal(8000, client.MaxInputTokens);
    }

    [Fact]
    public async Task Unauthorized_moves_to_the_next_entry()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.Unauthorized, ErrorBody("bad key", "invalid")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("first"), Entry("second")]);

        string result = await client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Format_400_retries_once_without_response_format()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(
                HttpStatusCode.BadRequest,
                ErrorBody("response_format of type json_object is not supported", "unsupported")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("primary", temperature: null, kwargsJson: null)]);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
        using JsonDocument first = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal("json_object", first.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        using JsonDocument second = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.False(second.RootElement.TryGetProperty("response_format", out _));
        Assert.False(second.RootElement.TryGetProperty("temperature", out _));
        Assert.False(second.RootElement.TryGetProperty("chat_template_kwargs", out _));
    }

    [Fact]
    public async Task Length_finish_fails_over_to_the_next_entry()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, LengthBody("partial")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("first"), Entry("second")]);

        string result = await client.ChatAsync(Messages, "merge-1", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Streaming_length_finish_fails_over_to_the_next_entry()
    {
        string truncated =
            "data: " + DeltaBody("Hel") + "\n\n"
            + "data: " + LengthDeltaBody("lo") + "\n\n"
            + "data: [DONE]\n";
        string complete = "data: " + DeltaBody("kept") + "\n\ndata: [DONE]\n";
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, truncated),
            new ScriptedReply(HttpStatusCode.OK, complete));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("first"), Entry("second")]);

        string result = await client.ChatAsync(Messages, "merge-1", null, true, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Length_finish_marks_the_only_entry_terminal_and_throws_without_retrying()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, LengthBody("partial")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "merge/vote-1", null, false, CancellationToken.None));

        Assert.Single(handler.Requests);
        Assert.Empty(time.Sleeps);
        Assert.Contains("merge/vote-1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("only", failure.Message, StringComparison.Ordinal);
        Assert.Contains("length", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Length_finish_on_all_entries_marks_them_terminal_and_throws_without_sleeps()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, LengthBody("partial")),
            new ScriptedReply(HttpStatusCode.OK, LengthBody("partial")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            clock: time.Clock,
            delay: time.Delay);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "merge-1", null, false, CancellationToken.None));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(time.Sleeps);
        Assert.Contains("merge-1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("first", failure.Message, StringComparison.Ordinal);
        Assert.Contains("second", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_content_fails_over_to_the_next_entry()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, ContentBody("")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("first"), Entry("second")]);

        string result = await client.ChatAsync(Messages, "assign-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Attempt_timeout_fails_over_to_the_next_entry()
    {
        var handler = new HangFirstHandler("key-first", ContentBody("kept"));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            attemptTimeout: TimeSpan.FromMilliseconds(100));

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Attempt_timeout_is_retried_until_success()
    {
        var time = new ScriptedTime();
        var handler = new HangFirstHandler("key-only", ContentBody("kept"), hangCount: 1);
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay,
            attemptTimeout: TimeSpan.FromMilliseconds(100));

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(time.Sleeps));
    }

    [Fact]
    public async Task Round_robin_starts_rotate_across_entries()
    {
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("a", url: "https://a.example.com/v1"),
                Entry("b", url: "https://b.example.com/v1"),
                Entry("c", url: "https://c.example.com/v1"),
            ]);

        for (int call = 0; call < 4; call++)
        {
            Assert.Equal(
                "ok",
                await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None));
        }

        Assert.Equal(
            [
                "https://a.example.com/v1/chat/completions",
                "https://b.example.com/v1/chat/completions",
                "https://c.example.com/v1/chat/completions",
                "https://a.example.com/v1/chat/completions",
            ],
            handler.Requests.Select(request => request.Url));
    }

    [Fact]
    public async Task Rate_limit_moves_the_same_call_to_the_next_entry_and_cools_the_first()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            RateLimited(2000),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("one")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("two")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("three")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: "https://first.example.com/v1"),
                Entry("second", url: "https://second.example.com/v1"),
            ],
            clock: time.Clock,
            delay: time.Delay);

        Assert.Equal("one", await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None));
        Assert.Equal("two", await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None));
        Assert.Equal("three", await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None));

        Assert.Empty(time.Sleeps);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("https://first.example.com/v1/chat/completions", handler.Requests[0].Url);
        Assert.DoesNotContain(
            handler.Requests.Skip(1),
            request => request.Url == "https://first.example.com/v1/chat/completions");
        Assert.All(
            handler.Requests.Skip(1),
            request => Assert.Equal("Bearer key-second", request.Authorization));
    }

    [Fact]
    public async Task Terminal_entry_is_skipped_on_later_cycles_while_transient_entry_backs_off()
    {
        var time = new ScriptedTime();
        using var cancellation = new CancellationTokenSource();
        Func<TimeSpan, CancellationToken, Task> delay = (wait, token) =>
        {
            time.Advance(wait);
            if (time.Sleeps.Count == 2)
            {
                cancellation.Cancel();
            }
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.Unauthorized, ErrorBody("nope", "auth")),
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("nope", "server")),
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("nope", "server")),
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("nope", "server")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            clock: time.Clock,
            delay: delay);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ChatAsync(Messages, "extract-0", null, false, cancellation.Token));

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(2, time.Sleeps.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), time.Sleeps[0]);
        Assert.Equal(TimeSpan.FromSeconds(2), time.Sleeps[1]);
    }

    [Theory]
    [InlineData(401, 429)]
    [InlineData(429, 401)]
    public async Task One_failed_entry_does_not_abort_a_cooling_entry(int firstStatus, int secondStatus)
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            StatusReply(firstStatus),
            StatusReply(secondStatus),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("first"), Entry("second")],
            clock: time.Clock,
            delay: time.Delay);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1000)],
            time.Sleeps);
    }

    [Fact]
    public async Task All_entries_cooling_waits_for_the_earliest_cooldown_then_succeeds()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            RateLimited(1000),
            RateLimited(2000),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: "https://first.example.com/v1"),
                Entry("second", url: "https://second.example.com/v1"),
            ],
            clock: time.Clock,
            delay: time.Delay);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1000)],
            time.Sleeps);
        Assert.Equal("https://first.example.com/v1/chat/completions", handler.Requests[2].Url);
    }

    [Fact]
    public async Task Rate_limit_cycles_keep_retrying_past_the_old_cap()
    {
        var time = new ScriptedTime();
        using var cancellation = new CancellationTokenSource();
        Func<TimeSpan, CancellationToken, Task> delay = (wait, token) =>
        {
            time.Advance(wait);
            if (time.Sleeps.Count == 5)
            {
                cancellation.Cancel();
            }
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        ScriptedReply[] limited = Enumerable.Range(0, 20)
            .Select(_ => RateLimited(1000))
            .ToArray();
        var handler = new ScriptedHandler(limited);
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: "https://first.example.com/v1"),
                Entry("second", url: "https://second.example.com/v1"),
            ],
            clock: time.Clock,
            delay: delay);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ChatAsync(Messages, "extract-0", null, false, cancellation.Token));

        Assert.Equal(8, handler.Requests.Count);
        Assert.Equal(
            [
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(2),
            ],
            time.Sleeps);
    }

    [Fact]
    public async Task Cooldown_shorter_than_large_backoff_wakes_at_cooldown()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            RateLimited(1000),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(5, handler.Requests.Count);
        Assert.Equal(
            [
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(4),
                TimeSpan.FromSeconds(2),
            ],
            time.Sleeps);
    }

    [Fact]
    public async Task Cooldown_longer_than_backoff_sleeps_backoff()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            RateLimited(5000),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay);

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            [
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(3),
            ],
            time.Sleeps);
    }

    [Fact]
    public async Task Jitter_seam_scales_the_backoff_between_retry_cycles()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: time.Delay,
            jitter: wait => TimeSpan.FromMilliseconds(wait.TotalMilliseconds * 2));

        string result = await client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal([TimeSpan.FromSeconds(2)], time.Sleeps);
    }

    [Fact]
    public async Task Sleeping_call_does_not_hold_the_concurrency_slot_from_other_work()
    {
        var sleeping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int pauses = 0;
        async Task Delay(TimeSpan wait, CancellationToken token)
        {
            if (Interlocked.Increment(ref pauses) == 1)
            {
                sleeping.TrySetResult();
                await release.Task.WaitAsync(token).ConfigureAwait(false);
            }
        }

        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.BadGateway, ErrorBody("down", "server")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [
                Entry("first", url: "https://first.example.com/v1"),
                Entry("second", url: "https://second.example.com/v1"),
            ],
            cap: 1,
            delay: Delay);

        Task<string> firstCall = client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);
        await sleeping.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            string secondResult = await client
                .ChatAsync(Messages, "extract-0", null, false, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("kept", secondResult);
        }
        finally
        {
            release.TrySetResult();
        }

        string firstResult = await firstCall.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("kept", firstResult);
        Assert.Equal(
            [
                "https://first.example.com/v1/chat/completions",
                "https://second.example.com/v1/chat/completions",
                "https://second.example.com/v1/chat/completions",
                "https://first.example.com/v1/chat/completions",
            ],
            handler.Requests.Select(request => request.Url));
    }

    [Fact]
    public async Task Rate_limit_then_success_steps_the_entry_gate_and_limits_concurrent_attempts()
    {
        var time = new ScriptedTime();
        var handler = new GateSequenceHandler();
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            cap: 4,
            clock: time.Clock,
            delay: time.Delay);

        Task<string> first = client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);
        await handler.SecondEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, client.GateFor(0).CurrentLimit);
        Assert.Equal(2, handler.Requests);

        Task<string> second = client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(1, handler.MaxActive);

        handler.ReleaseSecond.TrySetResult();

        Assert.Equal("first", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("second", await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(3, handler.Requests);
        Assert.Equal(1, handler.MaxActive);
        Assert.Equal(3, client.GateFor(0).CurrentLimit);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1000)],
            time.Sleeps);
    }

    [Fact]
    public async Task Failed_entry_is_retried_forever_with_backoff_capped_at_15_minutes()
    {
        var time = new ScriptedTime();
        using var cancellation = new CancellationTokenSource();
        Func<TimeSpan, CancellationToken, Task> delay = (wait, token) =>
        {
            time.Advance(wait);
            if (time.Sleeps.Count == 12)
            {
                cancellation.Cancel();
            }
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        ScriptedReply[] failures = Enumerable.Range(0, 12)
            .Select(_ => new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")))
            .ToArray();
        var handler = new ScriptedHandler(failures);
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("only")],
            clock: time.Clock,
            delay: delay);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ChatAsync(Messages, "extract-0", null, false, cancellation.Token));

        Assert.Equal(12, handler.Requests.Count);
        TimeSpan[] expectedSleeps =
        [
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(16),
            TimeSpan.FromSeconds(32),
            TimeSpan.FromSeconds(64),
            TimeSpan.FromSeconds(128),
            TimeSpan.FromSeconds(256),
            TimeSpan.FromSeconds(512),
            TimeSpan.FromSeconds(900),
            TimeSpan.FromSeconds(900),
        ];
        Assert.Equal(expectedSleeps, time.Sleeps);
    }

    [Fact]
    public async Task Exhausting_every_entry_waits_then_retries_until_success()
    {
        var time = new ScriptedTime();
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.InternalServerError, ErrorBody("boom", "server")),
            new ScriptedReply(HttpStatusCode.BadGateway, ErrorBody("down", "server")),
            new ScriptedReply(HttpStatusCode.OK, ContentBody("kept")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(
            http,
            [Entry("entry-a"), Entry("entry-b")],
            clock: time.Clock,
            delay: time.Delay);

        string result = await client.ChatAsync(Messages, "assign-2", null, false, CancellationToken.None);

        Assert.Equal("kept", result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(time.Sleeps));
    }

    [Fact]
    public async Task Missing_entries_throw_naming_the_env_file_and_block()
    {
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);
        string directory = WorkPaths.NewCaseDirectory("online-wire-empty");
        using OnlineWireClient client = Client(http, [], appDirectory: directory);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => client.ChatAsync(Messages, "extract-1", null, false, CancellationToken.None));

        Assert.Contains(Path.Combine(directory, OnlineEntry.FileName), failure.Message, StringComparison.Ordinal);
        Assert.Contains("extract-1", failure.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Concurrent_calls_never_exceed_the_cap()
    {
        var handler = new BlockingHandler();
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")], cap: 2);

        Task<string>[] calls = Enumerable.Range(0, 4)
            .Select(_ => client.ChatAsync(Messages, "extract-0", null, false, CancellationToken.None))
            .ToArray();
        for (int spin = 0; spin < 1000 && Volatile.Read(ref handler.Entered) < 2; spin++)
        {
            await Task.Delay(5, CancellationToken.None);
        }
        Assert.Equal(2, Volatile.Read(ref handler.Entered));
        handler.Release.SetResult();
        string[] results = await Task.WhenAll(calls);

        Assert.Equal(["ok", "ok", "ok", "ok"], results);
        Assert.True(handler.MaxInFlight <= 2);
    }

    [Fact]
    public async Task Cancelled_call_throws_without_sending()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.OK, ContentBody("ok")));
        using var http = new HttpClient(handler);
        using OnlineWireClient client = Client(http, [Entry("primary")]);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ChatAsync(Messages, "extract-0", null, false, cancelled.Token));

        Assert.Empty(handler.Requests);
    }

    private static string? Text(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out LogEventPropertyValue? value)
            && value is ScalarValue { Value: not null } scalar
            ? Convert.ToString(scalar.Value, CultureInfo.InvariantCulture)
            : null;

    private static int? Number(LogEvent logEvent, string property) =>
        int.TryParse(Text(logEvent, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;

    private static OnlineWireClient Client(
        HttpClient http,
        IReadOnlyList<OnlineEntry> entries,
        int cap = 4,
        string? appDirectory = null,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeSpan? attemptTimeout = null,
        Func<TimeSpan, TimeSpan>? jitter = null)
    {
        Func<TimeSpan, TimeSpan> deterministicJitter = jitter ?? (time => time);
        return attemptTimeout.HasValue
            ? new OnlineWireClient(
                http,
                entries,
                cap,
                appDirectory ?? WorkPaths.NewCaseDirectory("online-wire"),
                attemptTimeout.Value,
                clock,
                delay,
                deterministicJitter)
            : new OnlineWireClient(
                http,
                entries,
                cap,
                appDirectory ?? WorkPaths.NewCaseDirectory("online-wire"),
                clock,
                delay,
                deterministicJitter);
    }

    private static OnlineEntry Entry(
        string name,
        string url = "https://llm.example.com/v1",
        double? temperature = 0.5,
        string? kwargsJson = """{"enable_thinking":false}""",
        string? key = null,
        int maxInputTokens = 16000,
        string? reasoningEffort = null)
    {
        JsonElement? kwargs = kwargsJson is null
            ? null
            : JsonDocument.Parse(kwargsJson).RootElement.Clone();
        return new OnlineEntry(
            name,
            url,
            key ?? "key-" + name,
            "model-x",
            maxInputTokens,
            8000,
            temperature,
            kwargs,
            reasoningEffort);
    }

    private static ScriptedReply RateLimited(long retryAfterMs) =>
        new((HttpStatusCode)429, ErrorBody("slow down", "rate"), RetryAfter(retryAfterMs));

    private static ScriptedReply StatusReply(int status) =>
        status == 429
            ? RateLimited(1000)
            : new ScriptedReply((HttpStatusCode)status, ErrorBody("nope", "auth"));

    private static Dictionary<string, string> RetryAfter(long retryAfterMs = 2000) =>
        new() { ["retry-after-ms"] = retryAfterMs.ToString(CultureInfo.InvariantCulture) };

    private sealed class ScriptedTime
    {
        internal DateTimeOffset Now { get; private set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        internal List<TimeSpan> Sleeps { get; } = [];

        internal Func<DateTimeOffset> Clock => () => Now;

        internal void Advance(TimeSpan wait)
        {
            Now += wait;
            Sleeps.Add(wait);
        }

        internal Func<TimeSpan, CancellationToken, Task> Delay => (wait, _) =>
        {
            Advance(wait);
            return Task.CompletedTask;
        };
    }

    private static string ContentBody(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

    private static string ErrorBody(string message, string code) =>
        JsonSerializer.Serialize(new { error = new { message, code } });

    private static string DeltaBody(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content } } } });

    private static string LengthBody(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "length" } } });

    private static string LengthDeltaBody(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content }, finish_reason = "length" } } });

    private sealed record ScriptedReply(
        HttpStatusCode Status,
        string Body,
        Dictionary<string, string>? Headers = null);

    private sealed record RecordedRequest(HttpMethod Method, string Url, string? Authorization, string Body);

    private sealed class ScriptedHandler(params ScriptedReply[] replies) : HttpMessageHandler
    {
        private readonly Queue<ScriptedReply> _replies = new(replies);

        internal List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString(),
                body));
            if (_replies.Count == 0)
            {
                throw new InvalidOperationException("The client sent a request the test did not script.");
            }
            ScriptedReply reply = _replies.Dequeue();
            var response = new HttpResponseMessage(reply.Status)
            {
                Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
            };
            if (reply.Headers is not null)
            {
                foreach (KeyValuePair<string, string> header in reply.Headers)
                {
                    response.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            return response;
        }
    }

    private sealed class HangFirstHandler(string hangKey, string content, int hangCount = int.MaxValue)
        : HttpMessageHandler
    {
        private int _hangsLeft = hangCount;

        internal List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString(),
                body));
            if (request.Headers.Authorization?.Parameter == hangKey
                && Interlocked.Decrement(ref _hangsLeft) >= 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class GateSequenceHandler : HttpMessageHandler
    {
        private int _count;

        internal int Active;
        internal int MaxActive;
        internal TaskCompletionSource SecondEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseSecond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests => Volatile.Read(ref _count);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            int number = Interlocked.Increment(ref _count);
            int active = Interlocked.Increment(ref Active);
            int observed = MaxActive;
            while (active > observed
                && Interlocked.CompareExchange(ref MaxActive, active, observed) != observed)
            {
                observed = MaxActive;
            }

            try
            {
                if (number == 1)
                {
                    var limited = new HttpResponseMessage((HttpStatusCode)429)
                    {
                        Content = new StringContent(
                            ErrorBody("slow down", "rate"),
                            Encoding.UTF8,
                            "application/json"),
                    };
                    limited.Headers.TryAddWithoutValidation("retry-after-ms", "1000");
                    return limited;
                }

                if (number == 2)
                {
                    SecondEntered.TrySetResult();
                    await ReleaseSecond.Task.ConfigureAwait(false);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(ContentBody("first"), Encoding.UTF8, "application/json"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ContentBody("second"), Encoding.UTF8, "application/json"),
                };
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        internal int Entered;
        internal int Active;
        internal int MaxInFlight;
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Entered);
            int current = Interlocked.Increment(ref Active);
            int observed = MaxInFlight;
            while (current > observed
                && Interlocked.CompareExchange(ref MaxInFlight, current, observed) != observed)
            {
                observed = MaxInFlight;
            }
            try
            {
                await Release.Task.ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ContentBody("ok"), Encoding.UTF8, "application/json"),
            };
        }
    }
}
