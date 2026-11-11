using System.Net;
using System.Text.Json;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

/// <summary>
/// The Settings probe at its seam: the fixed two-passage block, the one-request success line with
/// the response-reported model, the same-entry schema downgrade, and the no-failover failure the
/// Settings layer reports verbatim.
/// </summary>
public sealed class VoiceFixProbeTests
{
    private const string OkLinePattern =
        "^LLM ok \u2014 \\d+ ms \u2014 37 in / 24 out \u2014 private/rewritten-model$";

    [Fact]
    public void Build_probe_renders_a_two_passage_two_id_block_without_narration()
    {
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) =
            VoiceFixPrompt.BuildProbe();

        Assert.Contains("1 = Tom", prefix, StringComparison.Ordinal);
        Assert.Contains("2 = Anna", prefix, StringComparison.Ordinal);
        Assert.True(roster.SetEquals(["1", "2"]));
        Assert.Equal(2, block.Passages.Count);
        Assert.All(block.Passages, passage => Assert.False(passage.IsNarrator));
        Assert.Equal([0, 1], block.Passages.Select(passage => passage.Index));
        Assert.Equal(["1", "2"], block.Passages.Select(passage => passage.SpeakerId));
        Assert.Contains("[0] speaker=1 ", block.Text, StringComparison.Ordinal);
        Assert.Contains("[1] speaker=2 ", block.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("narrator", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ok_line_reports_latency_usage_and_the_response_model()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply(
                "[]",
                promptTokens: 37,
                completionTokens: 24,
                model: "private/rewritten-model")));
        var probe = new VoiceFixProbe([VoiceFixTestData.OpenAiEntry()], harness.Client);

        string line = await probe.RunAsync(CancellationToken.None);

        Assert.Matches(OkLinePattern, line);
        RecordedRequest sent = Assert.Single(harness.Requests);
        Assert.Equal(VoiceFixTestData.OpenAiUrl, sent.Url);
        using JsonDocument document = JsonDocument.Parse(sent.Body);
        JsonElement root = document.RootElement;
        Assert.Equal(8000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("json_schema", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("0.0", root.GetProperty("temperature").GetRawText());
        Assert.False(root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public async Task Schema_downgrade_stays_on_the_same_entry_and_reports_ok()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError(
                    "invalid_request_error", "invalid_value", "response_format is not supported")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply(
                "[]",
                promptTokens: 37,
                completionTokens: 24,
                model: "private/rewritten-model")));
        var entries = new[] { VoiceFixTestData.OpenAiEntry(), VoiceFixTestData.AnthropicEntry() };
        var probe = new VoiceFixProbe(entries, harness.Client);

        string line = await probe.RunAsync(CancellationToken.None);

        Assert.Matches(OkLinePattern, line);
        Assert.Equal(2, harness.Requests.Count);
        Assert.All(harness.Requests, request => Assert.Equal(VoiceFixTestData.OpenAiUrl, request.Url));
        using JsonDocument document = JsonDocument.Parse(harness.Requests[1].Body);
        Assert.False(document.RootElement.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task A_primary_failure_never_fails_over_to_the_backup_entry()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.Unauthorized,
                VoiceFixTestData.OpenAiError("authentication_error", "invalid_api_key", "bad key")));
        var entries = new[] { VoiceFixTestData.OpenAiEntry(), VoiceFixTestData.AnthropicEntry() };
        var probe = new VoiceFixProbe(entries, harness.Client);

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(
            () => probe.RunAsync(CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Single(harness.Requests);
        Assert.Equal(VoiceFixTestData.OpenAiUrl, harness.Requests[0].Url);
    }

    [Fact]
    public async Task The_client_message_is_reported_verbatim()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.Unauthorized,
                VoiceFixTestData.OpenAiError("authentication_error", "invalid_api_key", "bad key")));
        var probe = new VoiceFixProbe([VoiceFixTestData.OpenAiEntry()], harness.Client);

        VoiceFixFailedException failure = await Assert.ThrowsAsync<VoiceFixFailedException>(
            () => probe.RunAsync(CancellationToken.None));

        Assert.True(
            failure.Message.StartsWith(
                "Voice fix failed for entry 'primary' block 'probe': ", StringComparison.Ordinal),
            failure.Message);
        Assert.Contains("message=bad key", failure.Message, StringComparison.Ordinal);
    }
}
