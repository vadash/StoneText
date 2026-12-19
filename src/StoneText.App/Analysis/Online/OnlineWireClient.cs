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
/// round-robin order and fail over past cooling, busy, or terminal entries. Permanent failures stop
/// an entry for the wire instance; transient failures and per-entry 429 cooldowns retry with
/// jittered exponential backoff capped at 15 minutes, and all-terminal calls throw visibly.
/// </summary>
public sealed partial class OnlineWireClient : IDisposable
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
    private readonly Func<TimeSpan, TimeSpan> _jitter;
    private readonly string?[] _terminalReasons;
    private readonly object _stateLock = new();
    private readonly int _cap;
    private readonly TimeSpan _attemptTimeout;
    private int _cursor = -1;

    /// <summary>The effective input token ceiling: the smallest entry limit in failover order.</summary>
    public int MaxInputTokens => _entries.Count == 0 ? 0 : _entries.Min(entry => entry.MaxInputTokens);

    /// <summary>Whether every entry thinks; an empty entry list reads as not thinking.</summary>
    public bool ThinkingEnabled => _entries.Count > 0 && _entries.All(entry => entry.ThinkingEnabled);

    /// <summary>The effective wire concurrency cap after clamping to at least one.</summary>
    internal int MaxConcurrency => _cap;

    /// <summary>One entry's rate gate, exposed for deterministic slot and limit assertions.</summary>
    internal RateLimitGate GateFor(int entryIndex) => _gates[entryIndex];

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
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<TimeSpan, TimeSpan>? jitter = null)
        : this(http, entries, maxConcurrency, appDirectory, DefaultAttemptTimeout, clock, delay, jitter)
    {
    }

    internal OnlineWireClient(
        HttpClient http,
        IReadOnlyList<OnlineEntry> entries,
        int maxConcurrency,
        string appDirectory,
        TimeSpan attemptTimeout,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<TimeSpan, TimeSpan>? jitter = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
        _appDirectory = appDirectory ?? throw new ArgumentNullException(nameof(appDirectory));
        int cap = Math.Max(1, maxConcurrency);
        _cap = cap;
        _attemptTimeout = attemptTimeout;
        _delay = delay ?? Task.Delay;
        _jitter = jitter ?? DefaultJitter;
        _terminalReasons = new string?[_entries.Count];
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
    /// Sends one OpenAI-compatible chat call starting at the next entry in round-robin order.
    /// Permanent entry failures stop that entry for the wire instance; transient failures and
    /// 429 cooldowns retry with jittered exponential backoff capped at 15 minutes. When every
    /// entry is terminal the call throws instead of retrying forever.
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
        int failureCycles = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (AllTerminal())
            {
                throw TerminalFailure(blockName);
            }

            bool anyReady = false;
            long earliestMs = long.MaxValue;
            RateLimitGate? earliest = null;
            RateLimitGate? busy = null;
            for (int offset = 0; offset < _entries.Count; offset++)
            {
                int index = (start + offset) % _entries.Count;
                if (TerminalReason(index) is not null)
                {
                    continue;
                }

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
                    gate,
                    messages,
                    blockName,
                    temperature,
                    streaming,
                    cancellationToken).ConfigureAwait(false);
                switch (outcome.Kind)
                {
                    case EntryOutcomeKind.Success:
                        return outcome.Content!;
                    case EntryOutcomeKind.RateLimited:
                        long cooldown = gate.CooldownRemainingMs;
                        if (cooldown > 0 && cooldown < earliestMs)
                        {
                            earliestMs = cooldown;
                            earliest = gate;
                        }
                        break;
                    case EntryOutcomeKind.PermanentFailure:
                        MarkTerminal(index, outcome.Reason!);
                        break;
                    case EntryOutcomeKind.Busy:
                        busy ??= gate;
                        break;
                    default:
                        anyReady = true;
                        break;
                }
            }

            if (AllTerminal())
            {
                throw TerminalFailure(blockName);
            }

            if (!anyReady && earliest is not null)
            {
                failureCycles++;
                TimeSpan backoff = _jitter(RetryDelay(failureCycles));
                long backoffMs = (long)backoff.TotalMilliseconds;
                long waitMs = Math.Min(earliestMs, backoffMs);
                Log.Information(
                    "Online wire {OnlineEvent}: block {BlockName} is cooling on {Entries}; waiting {DelayMs} ms before retry cycle {Cycle}.",
                    "retry-wait",
                    blockName,
                    EntryNames(),
                    waitMs,
                    failureCycles);
                if (earliestMs <= backoffMs)
                {
                    await earliest.WaitTurnAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _delay(backoff, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (!anyReady && busy is not null)
            {
                await busy.WaitForSlotChangeAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            failureCycles++;
            TimeSpan retryBackoff = _jitter(RetryDelay(failureCycles));
            Log.Information(
                "Online wire {OnlineEvent}: block {BlockName} failed on {Entries}; waiting {DelayMs} ms before retry cycle {Cycle}.",
                "retry-wait",
                blockName,
                EntryNames(),
                (long)retryBackoff.TotalMilliseconds,
                failureCycles);
            await _delay(retryBackoff, cancellationToken).ConfigureAwait(false);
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
        bool downgraded = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SendOutcome reply;
            await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                reply = await SendAsync(
                    entry,
                    messages,
                    null,
                    false,
                    !downgraded,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _inFlight.Release();
            }

            if (reply.Kind == SendKind.Retryable)
            {
                throw ProbeFailure(entry, blockName, "no response");
            }
            if (reply.Kind == SendKind.Malformed)
            {
                throw ProbeFailure(entry, blockName, reply.Reason!);
            }

            if ((int)reply.Status is >= 200 and < 300)
            {
                (string? content, string? failureReason) = ReadContent(reply.Payload);
                (string? model, int inputTokens, int outputTokens) = ReadProbeMeta(reply.Payload);
                if (content is null || string.IsNullOrEmpty(model))
                {
                    throw ProbeFailure(entry, blockName, failureReason ?? "empty or truncated reply");
                }
                return new ProbeOutcome(content, model, inputTokens, outputTokens);
            }

            if (reply.Status == HttpStatusCode.BadRequest
                && !downgraded
                && MentionsFormat(reply.Payload))
            {
                downgraded = true;
                continue;
            }

            throw ProbeFailure(entry, blockName, $"HTTP {(int)reply.Status} {reply.Status}");
        }
    }

    private async Task<EntryOutcome> TryEntryAsync(
        OnlineEntry entry,
        RateLimitGate gate,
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
            if (!gate.TryEnterSlot())
            {
                return EntryOutcome.Busy();
            }

            try
            {
                SendOutcome reply;
                await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    reply = await SendAsync(
                        entry,
                        messages,
                        temperature,
                        streaming,
                        !downgraded,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _inFlight.Release();
                }

                if (reply.Kind == SendKind.Retryable)
                {
                    LogFailover(entry, blockName, "no response");
                    return EntryOutcome.Transient();
                }
                if (reply.Kind == SendKind.Malformed)
                {
                    LogFailover(entry, blockName, reply.Reason!);
                    return EntryOutcome.Permanent(reply.Reason!);
                }

                if ((int)reply.Status is >= 200 and < 300)
                {
                    (string? content, string? failureReason) = streaming
                        ? AggregateSse(reply.Payload)
                        : ReadContent(reply.Payload);
                    if (content is not null)
                    {
                        gate.NoteSuccess();
                        return EntryOutcome.Succeeded(content);
                    }

                    string reason = failureReason ?? "empty or truncated reply";
                    LogFailover(entry, blockName, reason);
                    return EntryOutcome.Permanent(reason);
                }

                if (reply.Status == (HttpStatusCode)429)
                {
                    long? retryAfterMs = RetryAfterMs(reply.Headers!);
                    gate.NoteRateLimit(retryAfterMs);
                    LogFailover(
                        entry,
                        blockName,
                        retryAfterMs is { } millis
                            ? $"rate limit 429, retry after {millis} ms"
                            : "rate limit 429, no retry delay");
                    return EntryOutcome.Limited(retryAfterMs);
                }

                if (reply.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    string reason = $"auth refused (HTTP {(int)reply.Status})";
                    LogFailover(entry, blockName, reason);
                    return EntryOutcome.Permanent(reason);
                }

                if (reply.Status == HttpStatusCode.BadRequest
                    && !downgraded
                    && MentionsFormat(reply.Payload))
                {
                    downgraded = true;
                    LogFailover(entry, blockName, "format downgrade, retrying without response_format");
                    continue;
                }

                if (reply.Status == HttpStatusCode.RequestTimeout
                    || (int)reply.Status is >= 500 and <= 599)
                {
                    LogFailover(entry, blockName, $"HTTP {(int)reply.Status} {reply.Status}");
                    return EntryOutcome.Transient();
                }

                string statusReason = $"HTTP {(int)reply.Status} {reply.Status}";
                LogFailover(entry, blockName, statusReason);
                return EntryOutcome.Permanent(statusReason);
            }
            finally
            {
                gate.ReleaseSlot();
            }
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

    private static TimeSpan DefaultJitter(TimeSpan delay)
    {
        double extra = Random.Shared.NextDouble() * 0.25;
        long maxMs = (long)MaxRetryDelay.TotalMilliseconds;
        long ms = Math.Min((long)(delay.TotalMilliseconds * (1 + extra)), maxMs);
        return TimeSpan.FromMilliseconds(ms);
    }

    private string EntryNames() =>
        $"entr{(_entries.Count == 1 ? "y" : "ies")} "
        + string.Join(", ", _entries.Select(entry => $"'{entry.Name}'"));

    private string? TerminalReason(int index)
    {
        lock (_stateLock)
        {
            return _terminalReasons[index];
        }
    }

    private void MarkTerminal(int index, string reason)
    {
        lock (_stateLock)
        {
            _terminalReasons[index] ??= reason;
        }
    }

    private bool AllTerminal()
    {
        lock (_stateLock)
        {
            return _terminalReasons.All(reason => reason is not null);
        }
    }

    private Analysis.AnalysisFailedException TerminalFailure(string blockName)
    {
        string entries;
        lock (_stateLock)
        {
            entries = string.Join(
                "; ",
                _entries.Select((entry, index) =>
                    $"'{entry.Name}' ({_terminalReasons[index] ?? "unavailable"})"));
        }

        return new Analysis.AnalysisFailedException(
            $"Online analysis for block '{blockName}' has no usable entry: {entries}.",
            Analysis.AnalysisFailureKind.WorkerReported);
    }

    private enum EntryOutcomeKind
    {
        Success,
        RateLimited,
        TransientFailure,
        PermanentFailure,
        Busy,
    }

    private readonly record struct EntryOutcome(
        EntryOutcomeKind Kind,
        string? Content,
        long? RetryAfterMs,
        string? Reason)
    {
        public static EntryOutcome Succeeded(string content) =>
            new(EntryOutcomeKind.Success, content, null, null);

        public static EntryOutcome Limited(long? retryAfterMs) =>
            new(EntryOutcomeKind.RateLimited, null, retryAfterMs, null);

        public static EntryOutcome Transient() =>
            new(EntryOutcomeKind.TransientFailure, null, null, null);

        public static EntryOutcome Permanent(string reason) =>
            new(EntryOutcomeKind.PermanentFailure, null, null, reason);

        public static EntryOutcome Busy() =>
            new(EntryOutcomeKind.Busy, null, null, null);
    }

    private enum SendKind
    {
        Reply,
        Retryable,
        Malformed,
    }

    private readonly record struct SendOutcome(
        SendKind Kind,
        HttpStatusCode Status,
        string Payload,
        Dictionary<string, string>? Headers,
        string? Reason)
    {
        public static SendOutcome Reply(
            HttpStatusCode status,
            string payload,
            Dictionary<string, string> headers) =>
            new(SendKind.Reply, status, payload, headers, null);

        public static SendOutcome Retryable() =>
            new(SendKind.Retryable, default, "", null, null);

        public static SendOutcome Malformed(string reason) =>
            new(SendKind.Malformed, default, "", null, reason);
    }

    private async Task<SendOutcome> SendAsync(
        OnlineEntry entry,
        IReadOnlyList<OnlinePromptMessage> messages,
        double? temperature,
        bool streaming,
        bool withResponseFormat,
        CancellationToken cancellationToken)
    {
        double? effective = temperature ?? entry.Temperature;
        HttpRequestMessage request;
        try
        {
            string json = WriteBody(entry, messages, effective, streaming, withResponseFormat);
            request = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(Endpoint(entry.Url), UriKind.Absolute))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", entry.Key);
        }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException)
        {
            return SendOutcome.Malformed("malformed entry URL or key: " + exception.Message);
        }

        using (request)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(_attemptTimeout);
            try
            {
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

                return SendOutcome.Reply(response.StatusCode, payload, headers);
            }
            catch (FormatException exception)
            {
                return SendOutcome.Malformed("malformed entry URL or key: " + exception.Message);
            }
            catch (InvalidOperationException exception)
            {
                return SendOutcome.Malformed("invalid entry request: " + exception.Message);
            }
            catch (HttpRequestException)
            {
                return SendOutcome.Retryable();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return SendOutcome.Retryable();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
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
            if (!string.IsNullOrWhiteSpace(entry.ReasoningEffort))
            {
                writer.WriteString("reasoning_effort", entry.ReasoningEffort);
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

    public void Dispose() => _inFlight.Dispose();
}
