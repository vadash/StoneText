using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using StoneText.App.VoiceFix;

namespace StoneText.App.Tests.VoiceFix;

internal sealed record ScriptedReply(
    HttpStatusCode Status,
    string Body,
    TimeSpan? RetryAfter = null,
    bool HoldsUntilCanceled = false)
{
    internal static ScriptedReply Ok(string body) => new(HttpStatusCode.OK, body);

    internal static ScriptedReply Json(HttpStatusCode status, string body, TimeSpan? retryAfter = null) =>
        new(status, body, retryAfter);

    internal static ScriptedReply Holds() => new(HttpStatusCode.OK, "", HoldsUntilCanceled: true);
}

internal sealed record RecordedRequest(
    HttpMethod Method,
    string Url,
    string? UserAgent,
    string? Authorization,
    string? ApiKey,
    string? AnthropicVersion,
    string? ContentType,
    string Body);

internal sealed class ScriptedHttpHandler(params ScriptedReply[] replies) : HttpMessageHandler
{
    private readonly Queue<ScriptedReply> _replies = new(replies);

    internal List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? ""
            : await request.Content.ReadAsStringAsync(CancellationToken.None);
        Requests.Add(new RecordedRequest(
            request.Method,
            request.RequestUri!.OriginalString,
            Header(request, "User-Agent"),
            request.Headers.Authorization?.ToString(),
            Header(request, "x-api-key"),
            Header(request, "anthropic-version"),
            request.Content?.Headers.ContentType?.MediaType,
            body));
        if (_replies.Count == 0)
        {
            throw new InvalidOperationException(
                $"The client sent request {Requests.Count}, which the test did not script.");
        }
        ScriptedReply reply = _replies.Dequeue();
        if (reply.HoldsUntilCanceled)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        var response = new HttpResponseMessage(reply.Status)
        {
            Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
        };
        if (reply.RetryAfter is { } retryAfter)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        }
        return response;
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(", ", values)
            : null;
}

internal sealed class DelayRecorder
{
    internal List<TimeSpan> Waits { get; } = [];

    internal Task Wait(TimeSpan delay, CancellationToken cancellationToken)
    {
        Waits.Add(delay);
        return Task.CompletedTask;
    }
}

internal sealed class VoiceFixClientHarness : IDisposable
{
    private readonly HttpClient _http;

    internal VoiceFixClientHarness(params ScriptedReply[] replies)
        : this(VoiceFixClient.AttemptTimeout, replies)
    {
    }

    internal VoiceFixClientHarness(TimeSpan attemptTimeout, params ScriptedReply[] replies)
    {
        Handler = new ScriptedHttpHandler(replies);
        _http = new HttpClient(Handler);
        Client = new VoiceFixClient(_http, attemptTimeout, Delay.Wait);
    }

    internal ScriptedHttpHandler Handler { get; }

    internal DelayRecorder Delay { get; } = new();

    internal VoiceFixClient Client { get; }

    internal List<RecordedRequest> Requests => Handler.Requests;

    public void Dispose() => _http.Dispose();
}
