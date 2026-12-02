using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The first-entry probe: one fixed tiny block through the first valid entry only.
/// Any failure on entry one is reported under its own name; entry two stays untouched.
/// </summary>
public sealed class OnlineProbeTests
{
    [Fact]
    public async Task Success_line_carries_model_latency_and_token_counts()
    {
        string directory = WorkPaths.NewCaseDirectory("probe-success");
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, ProbeBody("kept", "probe-model-z", 37, 24)));
        using var http = new HttpClient(handler);

        string line = await OnlineProbe.RunAsync(
            http, [Entry("first"), Entry("second")], directory, CancellationToken.None);

        Assert.Contains("probe-model-z", line, StringComparison.Ordinal);
        Assert.Contains("37 in / 24 out", line, StringComparison.Ordinal);
        Assert.Contains("ms", line, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
        Assert.Equal("Bearer key-first", handler.Requests[0].Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Entry_one_failure_never_touches_entry_two(HttpStatusCode status)
    {
        string directory = WorkPaths.NewCaseDirectory("probe-fail-" + (int)status);
        var handler = new ScriptedHandler(
            new ScriptedReply(status, ErrorBody("nope", "boom")));
        using var http = new HttpClient(handler);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => OnlineProbe.RunAsync(
                http, [Entry("first"), Entry("second")], directory, CancellationToken.None));

        Assert.Contains("first", failure.Message, StringComparison.Ordinal);
        Assert.Contains(OnlineProbe.BlockName, failure.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Empty_reply_never_touches_entry_two()
    {
        string directory = WorkPaths.NewCaseDirectory("probe-empty");
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, ProbeBody("", "probe-model-z", 37, 24)));
        using var http = new HttpClient(handler);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => OnlineProbe.RunAsync(
                http, [Entry("first"), Entry("second")], directory, CancellationToken.None));

        Assert.Contains("first", failure.Message, StringComparison.Ordinal);
        Assert.Contains(OnlineProbe.BlockName, failure.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Missing_entries_name_the_env_file_without_sending()
    {
        string directory = WorkPaths.NewCaseDirectory("probe-no-entry");
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => OnlineProbe.RunAsync(http, [], directory, CancellationToken.None));

        Assert.Contains(OnlineEntry.FileName, failure.Message, StringComparison.Ordinal);
        Assert.Contains(OnlineProbe.BlockName, failure.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Probe_sends_the_stage_one_contract()
    {
        IReadOnlyList<OnlinePromptMessage> messages = OnlineProbe.BuildProbeMessages();

        Assert.Equal(2, messages.Count);
        string system = messages[0].Content;
        string user = messages[1].Content;
        Assert.Contains("stage 1", system, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"speakers\"", system, StringComparison.Ordinal);
        Assert.Contains("\"assignments\"", system, StringComparison.Ordinal);

        string keyed = Assert.Single(
            user.Split('\n'),
            line => line.Contains("\"Did you sleep well?\"", StringComparison.Ordinal));
        Assert.Matches(@"^\[[0-9a-z]{2,3}\] ", keyed);
        Assert.Contains(user.Split('\n'), line => line == "Morning light filled the kitchen.");
        Assert.Contains(user.Split('\n'), line => line == "Jon nodded and poured the tea.");
        Assert.DoesNotContain("(narration)", user, StringComparison.Ordinal);
        Assert.Contains("\"speakers\"", user, StringComparison.Ordinal);
        Assert.Contains("\"assignments\"", user, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_leaves_the_config_file_untouched()
    {
        string directory = WorkPaths.NewCaseDirectory("probe-side-effect");
        string path = Path.Combine(directory, OnlineEntry.FileName);
        string line = """{"name":"first","type":"openai","url":"https://llm.example.com/v1","key":"k","model":"m","max_input_tokens":16000,"max_output_tokens":8000}""";
        await File.WriteAllTextAsync(path, line + "\n", CancellationToken.None);
        byte[] before = await File.ReadAllBytesAsync(path, CancellationToken.None);
        DateTime mtime = File.GetLastWriteTimeUtc(path);
        var handler = new ScriptedHandler(
            new ScriptedReply(HttpStatusCode.OK, ProbeBody("kept", "probe-model-z", 37, 24)));
        using var http = new HttpClient(handler);

        await OnlineProbe.RunAsync(http, OnlineEntry.Load(directory), directory, CancellationToken.None);

        Assert.Equal(before, await File.ReadAllBytesAsync(path, CancellationToken.None));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));
    }

    private static OnlineEntry Entry(string name) =>
        new(name, "https://llm.example.com/v1", "key-" + name, "model-x", 16000, 8000, 0.5, null);

    private static string ProbeBody(string content, string model, int promptTokens, int completionTokens) =>
        JsonSerializer.Serialize(new
        {
            model,
            usage = new { prompt_tokens = promptTokens, completion_tokens = completionTokens },
            choices = new[] { new { message = new { content } } },
        });

    private static string ErrorBody(string message, string code) =>
        JsonSerializer.Serialize(new { error = new { message, code } });

    private sealed record ScriptedReply(HttpStatusCode Status, string Body);

    private sealed record RecordedRequest(string? Authorization);

    private sealed class ScriptedHandler(params ScriptedReply[] replies) : HttpMessageHandler
    {
        private readonly Queue<ScriptedReply> _replies = new(replies);

        internal List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(request.Headers.Authorization?.ToString()));
            if (_replies.Count == 0)
            {
                throw new InvalidOperationException("The probe sent a request the test did not script.");
            }
            ScriptedReply reply = _replies.Dequeue();
            return Task.FromResult(new HttpResponseMessage(reply.Status)
            {
                Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
