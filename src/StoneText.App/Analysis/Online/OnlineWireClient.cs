using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Serilog;
using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The OpenAI-compatible chat completions call for online analysis: Bearer auth per entry,
/// the entry model and token budget, the call-site temperature over the entry default, the
/// chat template kwargs passthrough, and the stream toggle. Calls start at the next entry in
/// round-robin order and fail over past cooling or failed entries; each entry owns its 429
/// cooldown, and a failed pass waits exponentially before retrying forever, capped at 15 minutes.
/// </summary>
public sealed class OnlineWireClient : IDisposable
{
    /// <summary>Connectivity setup budget; the request itself has no client-level timeout.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromMinutes(4);
    private const string EndpointSuffix = "/chat/completions";
    private static readonly ILogger Log = Serilog.Log.ForContext<OnlineWireClient>();

    private readonly HttpClient _http;
    private readonly IReadOnlyList<OnlineEntry> _entries;
    private readonly RateLimitGate[] _gates;
    private readonly string _appDirectory;
    private readonly SemaphoreSlim _inFlight;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly int _cap;
    private readonly TimeSpan _attemptTimeout;
    private int _cursor = -1;

    /// <summary>
    /// Entry-fixed temperature when every entry pins the same value; null keeps
    /// per-vote spread. A fixed value is never overridden: the call site must
    /// send it verbatim and skip the spread.
    /// </summary>
    public double? FixedTemperature
    {
        get
        {
            double? first = _entries.Count == 0 ? null : _entries[0].Temperature;
            if (first is null)
            {
                return null;
            }

            foreach (OnlineEntry entry in _entries)
            {
                if (entry.Temperature != first)
                {
                    return null;
                }
            }

            return first;
        }
    }

    /// <summary>
    /// Composes the client over one shared transport and the entries in failover order.
    /// </summary>
    public OnlineWireClient(
        HttpClient http,
        IReadOnlyList<OnlineEntry> entries,
        int maxConcurrency,
        string appDirectory,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
        : this(http, entries, maxConcurrency, appDirectory, DefaultAttemptTimeout, clock, delay)
    {
    }

    internal OnlineWireClient(
        HttpClient http,
        IReadOnlyList<OnlineEntry> entries,
        int maxConcurrency,
        string appDirectory,
        TimeSpan attemptTimeout,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
        _appDirectory = appDirectory ?? throw new ArgumentNullException(nameof(appDirectory));
        int cap = Math.Max(1, maxConcurrency);
        _cap = cap;
        _attemptTimeout = attemptTimeout;
        _delay = delay ?? Task.Delay;
        _inFlight = new SemaphoreSlim(_cap, _cap);
        _gates = new RateLimitGate[_entries.Count];
        for (int index = 0; index < _gates.Length; index++)
        {
            _gates[index] = new RateLimitGate(clock, delay, _cap);
        }
        Log.Information(
            "Online wire {OnlineEvent}: {Entries} entries ({EntryList}); concurrency cap {Concurrency}; app directory {AppDirectory}.",
            "wire-start",
            _entries.Count,
            string.Join("; ", _entries.Select(entry => entry.Name + " (" + entry.Model + ")")),
            _cap,
            _appDirectory);
    }

    /// <summary>Creates the shared transport: 15s connect, no overall timeout.</summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler { ConnectTimeout = ConnectTimeout })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

    /// <summary>The probe reply: the content plus the response-reported model and token counts.</summary>
    public sealed record ProbeOutcome(string Content, string Model, int InputTokens, int OutputTokens);

    /// <summary>
    /// Sends one OpenAI-compatible chat call starting at the next entry in round-robin order,
    /// failing over past entries that are cooling or that failed earlier in this call.
    /// </summary>
    /// <param name="messages">The prompt messages in wire order.</param>
    /// <param name="blockName">The caller block, named in every failure.</param>
    /// <param name="temperature">The call-site temperature, else the entry default.</param>
    /// <param name="streaming">True for SSE aggregation, false for one JSON reply.</param>
    public async Task<string> ChatAsync(
        IReadOnlyList<OnlinePromptMessage> messages,
        string blockName,
        double? temperature,
        bool streaming,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(blockName);
        if (_entries.Count == 0)
        {
            string path = Path.Combine(_appDirectory, OnlineEntry.FileName);
            throw new Analysis.AnalysisFailedException(
                $"Online analysis for block '{blockName}' found no usable entry in {path}.",
                Analysis.AnalysisFailureKind.WorkerReported);
        }

        int start = (int)((uint)Interlocked.Increment(ref _cursor) % (uint)_entries.Count);
        await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int failureCycles = 0;
            while (true)
            {
                bool anyReady = false;
                long earliestMs = long.MaxValue;
                RateLimitGate? earliest = null;
                for (int offset = 0; offset < _entries.Count; offset++)
                {
                    int index = (start + offset) % _entries.Count;
                    RateLimitGate gate = _gates[index];
                    long remaining = gate.CooldownRemainingMs;
                    if (remaining > 0)
                    {
                        if (remaining < earliestMs)
                        {
                            earliestMs = remaining;
                            earliest = gate;
                        }
                        continue;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    EntryOutcome outcome = await TryEntryAsync(
                        _entries[index],
                        messages,
                        blockName,
                        temperature,
                        streaming,
                        cancellationToken).ConfigureAwait(false);
                    if (outcome.Kind == EntryOutcomeKind.Success)
                    {
                        return outcome.Content!;
                    }
                    if (outcome.Kind == EntryOutcomeKind.RateLimited)
                    {
                        gate.NoteRateLimit(outcome.RetryAfterMs);
                        long cooldown = gate.CooldownRemainingMs;
                        if (cooldown > 0 && cooldown < earliestMs)
                        {
                            earliestMs = cooldown;
                            earliest = gate;
                        }
                        continue;
                    }
                    anyReady = true;
                }

                failureCycles++;
                TimeSpan backoff = RetryDelay(failureCycles);
                long backoffMs = (long)backoff.TotalMilliseconds;
                if (!anyReady && earliest is not null && earliestMs > backoffMs)
                {
                    Log.Information(
                        "Online wire {OnlineEvent}: block {BlockName} is cooling on {Entries}; parking {DelayMs} ms before retry cycle {Cycle}.",
                        "retry-wait",
                        blockName,
                        EntryNames(),
                        earliestMs,
                        failureCycles);
                    await earliest.WaitTurnAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Log.Information(
                        "Online wire {OnlineEvent}: block {BlockName} failed on {Entries}; waiting {DelayMs} ms before retry cycle {Cycle}.",
                        "retry-wait",
                        blockName,
                        EntryNames(),
                        backoffMs,
                        failureCycles);
                    await _delay(backoff, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _inFlight.Release();
        }
    }

    /// <summary>
    /// Sends one OpenAI-compatible chat call through the first entry only. A failure on that
    /// entry is reported under its own name and the next entry is never touched. The 429 park
    /// stays out: a 429 here is a reported failure, not a move sideways. The schema downgrade
    /// retries on the same entry because it is the pass builder's own behavior.
    /// </summary>
    public async Task<ProbeOutcome> ProbeFirstEntryAsync(
        IReadOnlyList<OnlinePromptMessage> messages,
        string blockName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(blockName);
        if (_entries.Count == 0)
        {
            string path = Path.Combine(_appDirectory, OnlineEntry.FileName);
            throw new Analysis.AnalysisFailedException(
                $"Online probe for block '{blockName}' found no usable entry in {path}.",
                Analysis.AnalysisFailureKind.WorkerReported);
        }

        OnlineEntry entry = _entries[0];
        await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool downgraded = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (HttpStatusCode status, string payload, Dictionary<string, string> headers)? reply =
                    await SendAsync(entry, messages, null, false, !downgraded, cancellationToken)
                        .ConfigureAwait(false);
                if (reply is null)
                {
                    throw ProbeFailure(entry, blockName, "no response");
                }

                if ((int)reply.Value.status is >= 200 and < 300)
                {
                    string? content = ReadContent(reply.Value.payload);
                    (string? model, int inputTokens, int outputTokens) = ReadProbeMeta(reply.Value.payload);
                    if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(model))
                    {
                        throw ProbeFailure(entry, blockName, "empty or truncated reply");
                    }
                    return new ProbeOutcome(content, model, inputTokens, outputTokens);
                }

                if (reply.Value.status == HttpStatusCode.BadRequest
                    && !downgraded
                    && MentionsFormat(reply.Value.payload))
                {
                    downgraded = true;
                    continue;
                }

                throw ProbeFailure(entry, blockName, $"HTTP {(int)reply.Value.status} {reply.Value.status}");
            }
        }
        finally
        {
            _inFlight.Release();
        }
    }

    private async Task<EntryOutcome> TryEntryAsync(
        OnlineEntry entry,
        IReadOnlyList<OnlinePromptMessage> messages,
        string blockName,
        double? temperature,
        bool streaming,
        CancellationToken cancellationToken)
    {
        bool downgraded = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (HttpStatusCode status, string payload, Dictionary<string, string> headers)? reply =
                await SendAsync(entry, messages, temperature, streaming, !downgraded, cancellationToken)
                    .ConfigureAwait(false);
            if (reply is null)
            {
                LogFailover(entry, blockName, "no response");
                return EntryOutcome.Failed();
            }

            if ((int)reply.Value.status is >= 200 and < 300)
            {
                string? content = streaming
                    ? AggregateSse(reply.Value.payload)
                    : ReadContent(reply.Value.payload);
                if (!string.IsNullOrEmpty(content))
                {
                    return EntryOutcome.Succeeded(content);
                }
                LogFailover(entry, blockName, "empty or truncated reply");
                return EntryOutcome.Failed();
            }

            if (reply.Value.status == (HttpStatusCode)429)
            {
                long? retryAfterMs = RetryAfterMs(reply.Value.headers);
                LogFailover(
                    entry,
                    blockName,
                    retryAfterMs is { } millis
                        ? $"rate limit 429, retry after {millis} ms"
                        : "rate limit 429, no retry delay");
                return EntryOutcome.Limited(retryAfterMs);
            }

            if (reply.Value.status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                LogFailover(entry, blockName, $"auth refused (HTTP {(int)reply.Value.status})");
                return EntryOutcome.Failed();
            }

            if (reply.Value.status == HttpStatusCode.BadRequest
                && !downgraded
                && MentionsFormat(reply.Value.payload))
            {
                downgraded = true;
                LogFailover(entry, blockName, "format downgrade, retrying without response_format");
                continue;
            }

            LogFailover(entry, blockName, $"HTTP {(int)reply.Value.status} {reply.Value.status}");
            return EntryOutcome.Failed();
        }
    }

    private static TimeSpan RetryDelay(int failureCycles)
    {
        long ms = (long)InitialRetryDelay.TotalMilliseconds;
        long maxMs = (long)MaxRetryDelay.TotalMilliseconds;
        for (int cycle = 1; cycle < failureCycles && ms < maxMs; cycle++)
        {
            ms = Math.Min(ms * 2, maxMs);
        }
        return TimeSpan.FromMilliseconds(ms);
    }

    private string EntryNames() =>
        $"entr{(_entries.Count == 1 ? "y" : "ies")} "
        + string.Join(", ", _entries.Select(entry => $"'{entry.Name}'"));

    private enum EntryOutcomeKind
    {
        Success,
        RateLimited,
        Failure,
    }

    private readonly record struct EntryOutcome(
        EntryOutcomeKind Kind,
        string? Content,
        long? RetryAfterMs)
    {
        public static EntryOutcome Succeeded(string content) =>
            new(EntryOutcomeKind.Success, content, null);

        public static EntryOutcome Limited(long? retryAfterMs) =>
            new(EntryOutcomeKind.RateLimited, null, retryAfterMs);

        public static EntryOutcome Failed() =>
            new(EntryOutcomeKind.Failure, null, null);
    }

    private async Task<(HttpStatusCode, string, Dictionary<string, string>)?> SendAsync(
        OnlineEntry entry,
        IReadOnlyList<OnlinePromptMessage> messages,
        double? temperature,
        bool streaming,
        bool withResponseFormat,
        CancellationToken cancellationToken)
    {
        double? effective = temperature ?? entry.Temperature;
        string json = WriteBody(entry, messages, effective, streaming, withResponseFormat);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(_attemptTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(entry.Url))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", entry.Key);
            using HttpResponseMessage response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                attempt.Token).ConfigureAwait(false);
            string payload = await response.Content
                .ReadAsStringAsync(attempt.Token)
                .ConfigureAwait(false);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }
            return (response.StatusCode, payload, headers);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    private static string WriteBody(
        OnlineEntry entry,
        IReadOnlyList<OnlinePromptMessage> messages,
        double? temperature,
        bool streaming,
        bool withResponseFormat)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("model", entry.Model);
            writer.WriteStartArray("messages");
            foreach (OnlinePromptMessage message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("role", message.Role);
                writer.WriteString("content", message.Content);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteNumber("max_tokens", entry.MaxOutputTokens);
            if (withResponseFormat)
            {
                writer.WriteStartObject("response_format");
                writer.WriteString("type", "json_object");
                writer.WriteEndObject();
            }
            if (temperature.HasValue)
            {
                writer.WriteNumber("temperature", temperature.Value);
            }
            if (entry.ChatTemplateKwargs is { } kwargs)
            {
                writer.WritePropertyName("chat_template_kwargs");
                kwargs.WriteTo(writer);
            }
            writer.WriteBoolean("stream", streaming);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Endpoint(string url)
    {
        string trimmed = url.TrimEnd('/');
        return trimmed.EndsWith(EndpointSuffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + EndpointSuffix;
    }

    private static bool MentionsFormat(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            string text = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object
                ? string.Join(
                    " ",
                    error.EnumerateObject().Select(property => property.Value.GetRawText()))
                : root.GetRawText();
            return text.Contains("response_format", StringComparison.OrdinalIgnoreCase)
                || text.Contains("json_object", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return payload.Contains("response_format", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void LogFailover(OnlineEntry entry, string blockName, string outcome) =>
        Log.Debug(
            "Online wire {OnlineEvent}: entry {EntryName} did not answer block {BlockName} ({Outcome}).",
            "entry-failover",
            entry.Name,
            blockName,
            outcome);

    private static Analysis.AnalysisFailedException ProbeFailure(
        OnlineEntry entry,
        string blockName,
        string reason) =>
        new(
            $"Online probe for block '{blockName}' failed on entry '{entry.Name}': {reason}.",
            Analysis.AnalysisFailureKind.WorkerReported);

    private static (string? Model, int InputTokens, int OutputTokens) ReadProbeMeta(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, 0, 0);
            }
            string? model = root.TryGetProperty("model", out JsonElement modelElement)
                && modelElement.ValueKind == JsonValueKind.String
                ? modelElement.GetString()
                : null;
            int inputTokens = 0;
            int outputTokens = 0;
            if (root.TryGetProperty("usage", out JsonElement usage)
                && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out JsonElement prompt)
                    && prompt.ValueKind == JsonValueKind.Number
                    && prompt.TryGetInt32(out int parsedPrompt))
                {
                    inputTokens = parsedPrompt;
                }
                if (usage.TryGetProperty("completion_tokens", out JsonElement completion)
                    && completion.ValueKind == JsonValueKind.Number
                    && completion.TryGetInt32(out int parsedCompletion))
                {
                    outputTokens = parsedCompletion;
                }
            }
            return (model, inputTokens, outputTokens);
        }
        catch (JsonException)
        {
            return (null, 0, 0);
        }
    }

    private static string? ReadContent(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return null;
            }
            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object
                || IsLengthFinish(choice)
                || !choice.TryGetProperty("message", out JsonElement message)
                || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out JsonElement content)
                || content.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            return content.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? AggregateSse(string payload)
    {
        var builder = new StringBuilder();
        foreach (string raw in payload.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                string data = line["data:".Length..].Trim();
                if (data == "[DONE]")
                {
                    break;
                }
                (string? delta, bool lengthFinish) = ReadDelta(data);
                if (delta is null || lengthFinish)
                {
                    return null;
                }
                builder.Append(delta);
            }
        }
        return builder.ToString();
    }

    private static (string? Delta, bool LengthFinish) ReadDelta(string data)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return (null, false);
            }
            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object)
            {
                return (null, false);
            }
            if (IsLengthFinish(choice))
            {
                return (null, true);
            }
            if (!choice.TryGetProperty("delta", out JsonElement delta)
                || delta.ValueKind != JsonValueKind.Object
                || !delta.TryGetProperty("content", out JsonElement content)
                || content.ValueKind != JsonValueKind.String)
            {
                return (null, false);
            }
            return (content.GetString(), false);
        }
        catch (JsonException)
        {
            return (null, false);
        }
    }

    /// <summary>
    /// A length finish means the provider cut the reply at the token cap. The content is
    /// incomplete, so the call fails instead of parsing it into a partial answer.
    /// </summary>
    private static bool IsLengthFinish(JsonElement choice) =>
        choice.TryGetProperty("finish_reason", out JsonElement finish)
        && finish.ValueKind == JsonValueKind.String
        && string.Equals(finish.GetString(), "length", StringComparison.Ordinal);

    private static long? RetryAfterMs(Dictionary<string, string> headers)
    {
        if (headers.TryGetValue("retry-after-ms", out string? millisText)
            && long.TryParse(millisText, out long millis)
            && millis > 0)
        {
            return millis;
        }
        if (headers.TryGetValue("retry-after", out string? secondsText)
            && double.TryParse(
                secondsText,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out double seconds)
            && seconds > 0)
        {
            return (long)(seconds * 1000);
        }
        return null;
    }

    public void Dispose() => _inFlight.Dispose();
}
