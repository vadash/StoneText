using System.Net;
using System.Net.Http;
using System.Text.Json;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixAnthropicWireTests
{
    private const string BlockName = "chapter 1";

    [Fact]
    public async Task Request_uses_native_messages_shape_with_one_cache_breakpoint()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(
                temperature: "0.4", chatTemplateKwargs: "{\"enable_thinking\": false}"),
            prefix, block, roster, BlockName, null, CancellationToken.None);

        Assert.Equal(1, outcome.Attempts);
        RecordedRequest sent = Assert.Single(harness.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal(VoiceFixTestData.AnthropicUrl, sent.Url);
        Assert.Equal("anthropic-key", sent.ApiKey);
        Assert.Null(sent.Authorization);
        Assert.Equal("2026-10-21", sent.AnthropicVersion);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Contains("Mozilla", sent.UserAgent, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(sent.Body, "cache_control"));
        using JsonDocument document = JsonDocument.Parse(sent.Body);
        JsonElement root = document.RootElement;
        Assert.Equal("claude-x", root.GetProperty("model").GetString());
        Assert.Equal(4000, root.GetProperty("max_tokens").GetInt32());
        Assert.False(root.TryGetProperty("max_completion_tokens", out _));
        Assert.False(root.TryGetProperty("response_format", out _));
        Assert.False(root.TryGetProperty("chat_template_kwargs", out _));
        Assert.False(root.TryGetProperty("top_p", out _));
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.Equal("0.4", root.GetProperty("temperature").GetRawText());
        JsonElement system = root.GetProperty("system");
        Assert.Equal(1, system.GetArrayLength());
        Assert.Equal("text", system[0].GetProperty("type").GetString());
        Assert.Equal(prefix, system[0].GetProperty("text").GetString());
        Assert.Equal("ephemeral", system[0].GetProperty("cache_control").GetProperty("type").GetString());
        JsonElement messages = root.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        JsonElement content = messages[0].GetProperty("content");
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal(block.Text, content[0].GetProperty("text").GetString());
        JsonElement outputConfig = root.GetProperty("output_config");
        Assert.Equal("low", outputConfig.GetProperty("effort").GetString());
        JsonElement format = outputConfig.GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.False(format.TryGetProperty("name", out _));
        Assert.False(format.TryGetProperty("strict", out _));
        VoiceFixTestData.AssertStrictSchema(format.GetProperty("schema"));
    }

    [Fact]
    public async Task Response_joins_text_blocks_and_maps_stop_reason_and_usage()
    {
        string reply = """
            {"content":[{"type":"thinking","thinking":"hidden"},{"type":"text","text":"[{\"i\": 1,"},{"type":"text","text":" \"code\": \"12\"}]"}],"stop_reason":"end_turn","usage":{"input_tokens":90,"output_tokens":5,"cache_read_input_tokens":17}}
            """;
        using var harness = new VoiceFixClientHarness(ScriptedReply.Ok(reply));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Equal([new VoiceFixCorrection(1, "12")], outcome.Corrections);
        Assert.Equal("end_turn", outcome.FinishReason);
        Assert.Equal(90, outcome.PromptTokens);
        Assert.Equal(5, outcome.CompletionTokens);
        Assert.Equal(17, outcome.CacheReadTokens);
        Assert.Equal(1, outcome.Attempts);
        string usage = Assert.Single(log, line => line.Contains("usage", StringComparison.Ordinal));
        Assert.Contains("cache_read=17", usage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_usage_reads_as_zero()
    {
        string reply = """{"content":[{"type":"text","text":"[]"}],"stop_reason":"end_turn","usage":null}""";
        using var harness = new VoiceFixClientHarness(ScriptedReply.Ok(reply));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal(0, outcome.PromptTokens);
        Assert.Equal(0, outcome.CompletionTokens);
        Assert.Equal(0, outcome.CacheReadTokens);
    }

    [Fact]
    public async Task Schema_400_drops_format_but_keeps_the_prompt_and_effort()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.AnthropicError(
                    "invalid_request_error", "output_config.format is not supported")),
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        using JsonDocument first = JsonDocument.Parse(harness.Requests[0].Body);
        using JsonDocument second = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.True(first.RootElement.GetProperty("output_config").TryGetProperty("format", out _));
        JsonElement outputConfig = second.RootElement.GetProperty("output_config");
        Assert.False(outputConfig.TryGetProperty("format", out _));
        Assert.Equal("low", outputConfig.GetProperty("effort").GetString());
        Assert.Equal(
            first.RootElement.GetProperty("system").GetRawText(),
            second.RootElement.GetProperty("system").GetRawText());
        Assert.Equal(
            first.RootElement.GetProperty("messages").GetRawText(),
            second.RootElement.GetProperty("messages").GetRawText());
        Assert.Equal(4000, second.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Contains(log, line => line.Contains("downgrade", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Second_schema_400_is_schema_exhausted_after_two_sends()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.AnthropicError(
                    "invalid_request_error", "output_config.format is not supported")),
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.AnthropicError(
                    "invalid_request_error", "output_config.format is not supported")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.SchemaExhausted, failure.Kind);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Contains("backup", failure.Message, StringComparison.Ordinal);
        Assert.Contains(BlockName, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Degenerate_schema_reply_downgrades_with_identical_prompt_bytes()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("All good, no changes needed.")),
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal(2, outcome.Attempts);
        using JsonDocument first = JsonDocument.Parse(harness.Requests[0].Body);
        using JsonDocument second = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.True(first.RootElement.GetProperty("output_config").TryGetProperty("format", out _));
        Assert.False(second.RootElement.GetProperty("output_config").TryGetProperty("format", out _));
        Assert.Equal(
            first.RootElement.GetProperty("system").GetRawText(),
            second.RootElement.GetProperty("system").GetRawText());
        Assert.Equal(
            first.RootElement.GetProperty("messages").GetRawText(),
            second.RootElement.GetProperty("messages").GetRawText());
        Assert.Equal(1, CountOccurrences(harness.Requests[1].Body, "cache_control"));
    }

    [Fact]
    public async Task Prompt_only_degenerate_retries_once_then_fails_as_degenerate()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("no array here")),
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("still prose")),
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("more prose")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Degenerate, failure.Kind);
        Assert.Equal(3, harness.Requests.Count);
    }

    [Fact]
    public async Task Refusal_stop_reason_is_refused_after_one_send()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("", stopReason: "refusal")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Refused, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task Model_context_window_exceeded_is_an_entry_fault()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply(
                "[]", stopReason: "model_context_window_exceeded")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Single(harness.Requests);
    }

    [Fact]
    public async Task Prompt_too_long_400_is_an_entry_fault()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.AnthropicError(
                    "invalid_request_error", "prompt is too long: 30000 tokens > 20000 maximum")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Contains("too long", failure.Message, StringComparison.Ordinal);
        Assert.Single(harness.Requests);
    }

    [Fact]
    public async Task Overloaded_529_retries_once_then_exhausts_transiently()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                (HttpStatusCode)529,
                VoiceFixTestData.AnthropicError("overloaded_error", "Overloaded")),
            ScriptedReply.Json(
                (HttpStatusCode)529,
                VoiceFixTestData.AnthropicError("overloaded_error", "Overloaded")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.TransientExhausted, failure.Kind);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Single(harness.Delay.Waits);
    }

    [Fact]
    public async Task Spend_error_code_is_spend_limit()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.AnthropicError(
                    "rate_limit_error", "Spend limit reached.", errorCode: "enforced_spend_limit_reached")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.SpendLimit, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task Malformed_success_envelope_without_content_is_an_entry_fault()
    {
        using var harness = new VoiceFixClientHarness(ScriptedReply.Ok("{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Contains("content", failure.Message, StringComparison.Ordinal);
        Assert.Single(harness.Requests);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int start = 0;
        while ((start = text.IndexOf(value, start, StringComparison.Ordinal)) >= 0)
        {
            count++;
            start += value.Length;
        }
        return count;
    }
}
