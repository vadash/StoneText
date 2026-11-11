using System.Net;
using System.Net.Http;
using System.Text.Json;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixClientTests
{
    private const string BlockName = "chapter 1";

    [Fact]
    public async Task Posts_the_verbatim_url_with_the_exact_openai_shape()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal("stop", outcome.FinishReason);
        Assert.Equal(120, outcome.PromptTokens);
        Assert.Equal(3, outcome.CompletionTokens);
        Assert.Equal(0, outcome.CacheReadTokens);
        Assert.Equal(1, outcome.Attempts);
        RecordedRequest sent = Assert.Single(harness.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal(VoiceFixTestData.OpenAiUrl, sent.Url);
        Assert.Equal("Bearer test-key", sent.Authorization);
        Assert.Null(sent.ApiKey);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Contains("Mozilla", sent.UserAgent, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(sent.Body);
        JsonElement root = document.RootElement;
        Assert.Equal("model-x", root.GetProperty("model").GetString());
        Assert.Equal(8000, root.GetProperty("max_tokens").GetInt32());
        Assert.False(root.TryGetProperty("max_completion_tokens", out _));
        JsonElement messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(prefix, messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal(block.Text, messages[1].GetProperty("content").GetString());
        JsonElement format = root.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        JsonElement schema = format.GetProperty("json_schema");
        Assert.Equal("voice_corrections", schema.GetProperty("name").GetString());
        Assert.True(schema.GetProperty("strict").GetBoolean());
        VoiceFixTestData.AssertStrictSchema(schema.GetProperty("schema"));
        Assert.Equal("0.0", root.GetProperty("temperature").GetRawText());
        Assert.False(root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.False(root.TryGetProperty("top_p", out _));
    }

    [Fact]
    public async Task Optional_openai_fields_are_omitted_when_the_entry_does_not_carry_them()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(temperature: null, chatTemplateKwargs: null),
            prefix, block, roster, BlockName, null, CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(harness.Requests[0].Body);
        Assert.False(document.RootElement.TryGetProperty("temperature", out _));
        Assert.False(document.RootElement.TryGetProperty("chat_template_kwargs", out _));
        Assert.Equal(8000, document.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.True(document.RootElement.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task Success_applies_corrections_and_logs_one_usage_line()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply(
                """[{"i": 1, "code": "12"}]""", promptTokens: 120, completionTokens: 7)));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Equal([new VoiceFixCorrection(1, "12")], outcome.Corrections);
        string usage = Assert.Single(log, line => line.Contains("usage", StringComparison.Ordinal));
        Assert.Contains("prompt=120", usage, StringComparison.Ordinal);
        Assert.Contains("completion=7", usage, StringComparison.Ordinal);
        Assert.Contains("cache_read=0", usage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Openai_schema_400_downgrades_to_prompt_only_and_succeeds()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error", "invalid_value", "response_format is not supported")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        using JsonDocument first = JsonDocument.Parse(harness.Requests[0].Body);
        using JsonDocument second = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.True(first.RootElement.TryGetProperty("response_format", out _));
        Assert.False(second.RootElement.TryGetProperty("response_format", out _));
        Assert.Equal(prefix, second.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal(block.Text, second.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.Equal("0.0", second.RootElement.GetProperty("temperature").GetRawText());
        Assert.Contains(log, line => line.Contains("downgrade", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Openai_second_schema_400_is_schema_exhausted_after_two_sends()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error", "invalid_value", "response_format is not supported")),
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error", "invalid_value", "response_format is not supported")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.SchemaExhausted, failure.Kind);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains(BlockName, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Openai_max_tokens_400_retries_with_max_completion_tokens_without_a_delay()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error",
                    "unsupported_parameter",
                    "Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("""[{"i": 1, "code": "12"}]""")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Equal([new VoiceFixCorrection(1, "12")], outcome.Corrections);
        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Empty(harness.Delay.Waits);
        using JsonDocument second = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.Equal(8000, second.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(second.RootElement.TryGetProperty("max_tokens", out _));
        Assert.True(second.RootElement.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task Degenerate_schema_reply_downgrades_and_keeps_the_prompt_bytes()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("All good, no changes needed.")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Empty(outcome.Corrections);
        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        using JsonDocument first = JsonDocument.Parse(harness.Requests[0].Body);
        using JsonDocument second = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.True(first.RootElement.TryGetProperty("response_format", out _));
        Assert.False(second.RootElement.TryGetProperty("response_format", out _));
        Assert.Equal(prefix, second.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal(block.Text, second.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.DoesNotContain("Reply schema", second.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(log, line => line.Contains("degenerate", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("downgrade", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Prompt_only_degenerate_retries_once_then_fails_as_degenerate()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("no array here")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("still prose")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("more prose")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Degenerate, failure.Kind);
        Assert.Equal(3, harness.Requests.Count);
        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains(BlockName, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_only_reply_is_degenerate_and_fails_after_the_ladder()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("""[{"i": 0, "code": "Tom"}]""")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("""[{"i": 9, "code": "3"}]""")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("still prose")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Degenerate, failure.Kind);
        Assert.Equal(3, harness.Requests.Count);
    }

    [Fact]
    public async Task Openai_message_refusal_is_refused_after_one_send()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply(
                content: "", refusal: "I cannot help with that.")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Refused, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task Openai_content_filter_finish_reason_is_refused_after_one_send()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("", finishReason: "content_filter")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Refused, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task Transient_500_then_success_retries_once_after_one_delay()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "<html>upstream error</html>"),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        var log = new List<string>();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, log.Add, CancellationToken.None);

        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Equal(harness.Requests[0].Body, harness.Requests[1].Body);
        TimeSpan wait = Assert.Single(harness.Delay.Waits);
        Assert.InRange(wait, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(2600));
        Assert.Contains(log, line => line.Contains("transient", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_transient_failures_end_as_transient_exhausted()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "{}"),
            ScriptedReply.Json(HttpStatusCode.BadGateway, "{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.TransientExhausted, failure.Kind);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Single(harness.Delay.Waits);
    }

    [Fact]
    public async Task Per_attempt_timeout_is_transient_and_exhausts_after_one_retry()
    {
        using var harness = new VoiceFixClientHarness(
            TimeSpan.FromTicks(1), ScriptedReply.Holds(), ScriptedReply.Holds());
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.TransientExhausted, failure.Kind);
        Assert.Single(harness.Delay.Waits);
    }

    [Fact]
    public async Task Spend_code_on_429_without_retry_after_is_spend_limit()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError(
                    "insufficient_quota", "credit_balance_exhausted", "Your credit balance is too low.")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.SpendLimit, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task Retry_after_of_120_seconds_waits_121_seconds_and_retries()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError("rate_limit_error", "rate_limit_exceeded", "Slow down."),
                retryAfter: TimeSpan.FromSeconds(120)),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome outcome = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Equal(2, outcome.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(121), Assert.Single(harness.Delay.Waits));
    }

    [Fact]
    public async Task Retry_after_over_120_seconds_is_rate_limited()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError("rate_limit_error", "rate_limit_exceeded", "Slow down."),
                retryAfter: TimeSpan.FromSeconds(121)));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.RateLimited, failure.Kind);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.Delay.Waits);
    }

    [Fact]
    public async Task The_four_request_budget_is_never_exceeded()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error", "unsupported_parameter", "max_tokens is not supported")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("schema rung prose")),
            ScriptedReply.Json(HttpStatusCode.ServiceUnavailable, "{}"),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("prompt-only prose")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.Degenerate, failure.Kind);
        Assert.Equal(4, harness.Requests.Count);
    }

    [Fact]
    public async Task Context_length_400_is_an_entry_fault()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error",
                    "context_length_exceeded",
                    "This model's maximum context length is exceeded.")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Single(harness.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task Client_statuses_are_entry_faults(HttpStatusCode status)
    {
        using var harness = new VoiceFixClientHarness(ScriptedReply.Json(status, "{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Single(harness.Requests);
    }

    [Fact]
    public async Task Unclassified_400_is_an_entry_fault_naming_the_status_and_code()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError("invalid_request_error", "weird_code", "Something odd.")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Contains("400", failure.Message, StringComparison.Ordinal);
        Assert.Contains("weird_code", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_success_envelope_is_an_entry_fault_naming_the_problem()
    {
        using var harness = new VoiceFixClientHarness(ScriptedReply.Ok("{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(() =>
            harness.Client.FixBlockAsync(
                VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
                BlockName, null, CancellationToken.None));

        Assert.Equal(VoiceFixFailureKind.EntryFault, failure.Kind);
        Assert.Contains("choices", failure.Message, StringComparison.Ordinal);
        Assert.Single(harness.Requests);
    }

    [Fact]
    public async Task One_client_instance_serves_both_entry_types_sequentially()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")),
            ScriptedReply.Ok(VoiceFixTestData.AnthropicReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();

        VoiceFixOutcome openAi = await harness.Client.FixBlockAsync(
            VoiceFixTestData.OpenAiEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);
        VoiceFixOutcome anthropic = await harness.Client.FixBlockAsync(
            VoiceFixTestData.AnthropicEntry(), prefix, block, roster,
            BlockName, null, CancellationToken.None);

        Assert.Equal(1, openAi.Attempts);
        Assert.Equal(1, anthropic.Attempts);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Equal("Bearer test-key", harness.Requests[0].Authorization);
        Assert.Null(harness.Requests[1].Authorization);
        Assert.Equal("anthropic-key", harness.Requests[1].ApiKey);
        Assert.Contains("Mozilla", harness.Requests[0].UserAgent, StringComparison.Ordinal);
        Assert.Contains("Mozilla", harness.Requests[1].UserAgent, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateHttpClient_uses_an_infinite_overall_timeout()
    {
        using HttpClient http = VoiceFixClient.CreateHttpClient();

        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
    }
}
