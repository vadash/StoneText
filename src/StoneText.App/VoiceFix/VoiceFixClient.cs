using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace StoneText.App.VoiceFix;

/// <summary>
/// The wire adapter an entry dispatches to. The env line's <c>type</c> is the only dispatch key;
/// the model name and the URL never choose the contract.
/// </summary>
internal enum VoiceFixEntryType
{
    OpenAi,
    Anthropic,
}

internal sealed record VoiceFixEntry(
    string Name,
    VoiceFixEntryType Type,
    string Url,
    string Key,
    string Model,
    int MaxInputTokens,
    int MaxOutputTokens,
    JsonElement? Temperature,
    JsonElement? ChatTemplateKwargs);

internal sealed record VoiceFixOutcome(
    IReadOnlyList<VoiceFixCorrection> Corrections,
    string? FinishReason,
    int PromptTokens,
    int CompletionTokens,
    int CacheReadTokens,
    int Attempts,
    string? ModelName = null);

/// <summary>
/// The failure class the failover pass routes on. The client never moves to another entry itself;
/// it reports the failing entry and its condition so the pass can decide whether to fail over,
/// park, or abort.
/// </summary>
internal enum VoiceFixFailureKind
{
    EntryFault,
    Refused,
    SchemaExhausted,
    Degenerate,
    TransientExhausted,
    RateLimited,
    SpendLimit,
}

internal sealed class VoiceFixFailedException(
    string entryName,
    string blockName,
    string reason,
    VoiceFixFailureKind kind,
    TimeSpan? retryAfter = null)
    : Exception($"Voice fix failed for entry '{entryName}' block '{blockName}': {reason} [{kind}].")
{
    public string EntryName { get; } = entryName;

    public string BlockName { get; } = blockName;

    /// <summary>The named condition behind the failure, without the entry and block prefix.</summary>
    public string Reason { get; } = reason;

    public VoiceFixFailureKind Kind { get; } = kind;

    /// <summary>The provider's park deadline on a rate-limit failure, otherwise null.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Runs the deterministic per-entry request ladder for one block: schema rung, prompt-only
/// downgrade, token-field retry, and the single transient retry. One <see cref="HttpClient"/> is
/// supplied once and serves every entry; requests are sequential and non-streaming.
/// </summary>
internal sealed class VoiceFixClient
{
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(240);

    private const int MaxHttpSends = 4;
    private static readonly TimeSpan TransientBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryAfterSlack = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan MaxJitter = TimeSpan.FromMilliseconds(500);
    private static readonly HashSet<string> SpendCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "credit_balance_exhausted",
        "organization_spend_limit_exceeded",
        "project_spend_limit_exceeded",
        "organization_usage_limit_exceeded",
        "enforced_spend_limit_reached",
    };
    private static readonly VoiceFixWire OpenAiWire = new VoiceFixOpenAiWire();
    private static readonly VoiceFixWire AnthropicWire = new VoiceFixAnthropicWire();

    private readonly HttpClient _http;
    private readonly TimeSpan _attemptTimeout;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public VoiceFixClient(HttpClient http)
        : this(http, AttemptTimeout)
    {
    }

    internal VoiceFixClient(
        HttpClient http,
        TimeSpan attemptTimeout,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _attemptTimeout = attemptTimeout;
        _delay = delay ?? (static (wait, cancellation) => Task.Delay(wait, cancellation));
    }

    internal static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler { ConnectTimeout = ConnectTimeout })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

    public async Task<VoiceFixOutcome> FixBlockAsync(
        VoiceFixEntry entry,
        string systemPrefix,
        VoiceFixUserBlock block,
        IReadOnlySet<string> roster,
        string blockName,
        Action<string>? log,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(systemPrefix);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(blockName);

        Action<string> report = log ?? (_ => { });
        VoiceFixWire wire = entry.Type == VoiceFixEntryType.Anthropic ? AnthropicWire : OpenAiWire;
        VoiceFixRung rung = VoiceFixRung.Schema;
        VoiceFixTokenField tokenField = VoiceFixTokenField.MaxTokens;
        bool downgraded = false;
        bool fieldRetried = false;
        bool freshRetried = false;
        bool transientRetried = false;
        int sends = 0;

        async Task RetryTransientAsync(string reason)
        {
            if (transientRetried || sends >= MaxHttpSends)
            {
                throw Fail(
                    entry,
                    blockName,
                    VoiceFixFailureKind.TransientExhausted,
                    $"no transient retry budget is left ({reason})");
            }
            transientRetried = true;
            report($"voice-fix block '{blockName}': transient failure on entry '{entry.Name}', retrying once ({reason})");
            await _delay(TransientBackoff + Jitter(), cancellation);
        }

        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (sends >= MaxHttpSends)
            {
                throw Fail(entry, blockName, VoiceFixFailureKind.TransientExhausted, "the four-request budget is spent");
            }
            sends++;
            VoiceFixWireResponse response;
            try
            {
                response = await SendAsync(wire, entry, rung, tokenField, systemPrefix, block.Text, cancellation);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                await RetryTransientAsync("per-attempt timeout");
                continue;
            }
            catch (HttpRequestException exception)
            {
                await RetryTransientAsync($"transport failure: {exception.Message}");
                continue;
            }

            if (response.IsSuccess)
            {
                VoiceFixWireReply reply = response.Reply
                    ?? throw Fail(
                        entry,
                        blockName,
                        VoiceFixFailureKind.EntryFault,
                        response.Error?.Message ?? "malformed success envelope");
                if (reply.IsRefusal
                    || reply.FinishReason is "content_filter" or "refusal")
                {
                    throw Fail(
                        entry,
                        blockName,
                        VoiceFixFailureKind.Refused,
                        $"the provider refused the request ({reply.FinishReason ?? "refusal"})");
                }
                if (reply.FinishReason == "model_context_window_exceeded")
                {
                    throw Fail(
                        entry,
                        blockName,
                        VoiceFixFailureKind.EntryFault,
                        "the prompt exceeded the model context window");
                }
                VoiceFixValidation validation = VoiceFixReply.Validate(
                    reply.Content, reply.FinishReason, block.Passages, roster, blockName, report);
                if (!validation.IsDegenerate)
                {
                    report(UsageLine(entry, blockName, rung, reply, sends));
                    return new VoiceFixOutcome(
                        validation.Corrections,
                        reply.FinishReason,
                        reply.PromptTokens,
                        reply.CompletionTokens,
                        reply.CacheReadTokens,
                        sends,
                        reply.Model);
                }
                if (rung == VoiceFixRung.Schema && !downgraded)
                {
                    if (sends >= MaxHttpSends)
                    {
                        throw Fail(entry, blockName, VoiceFixFailureKind.SchemaExhausted, "the schema rung failed with no request budget left");
                    }
                    downgraded = true;
                    rung = VoiceFixRung.PromptOnly;
                    report($"voice-fix block '{blockName}': schema rung reply was degenerate; downgrade to prompt-only for entry '{entry.Name}'");
                    continue;
                }
                if (rung == VoiceFixRung.PromptOnly && !freshRetried && sends < MaxHttpSends)
                {
                    freshRetried = true;
                    report($"voice-fix block '{blockName}': prompt-only reply was degenerate; retrying entry '{entry.Name}' once");
                    continue;
                }
                throw Fail(entry, blockName, VoiceFixFailureKind.Degenerate, "no parseable correction array");
            }

            VoiceFixWireError error = response.Error ?? new VoiceFixWireError(null, null, null);
            string detail = Detail(response.Status, error);
            switch ((int)response.Status)
            {
                case 400:
                    if (Mentions(error, "schema", "json_schema", "response_format", "output_config"))
                    {
                        if (rung == VoiceFixRung.Schema && !downgraded && sends < MaxHttpSends)
                        {
                            downgraded = true;
                            rung = VoiceFixRung.PromptOnly;
                            report($"voice-fix block '{blockName}': schema rung rejected ({detail}); downgrade to prompt-only for entry '{entry.Name}'");
                            continue;
                        }
                        throw Fail(entry, blockName, VoiceFixFailureKind.SchemaExhausted, detail);
                    }
                    if (entry.Type == VoiceFixEntryType.OpenAi
                        && Mentions(error, "max_tokens", "max_completion_tokens"))
                    {
                        if (!fieldRetried && sends < MaxHttpSends)
                        {
                            fieldRetried = true;
                            tokenField = VoiceFixTokenField.MaxCompletionTokens;
                            report($"voice-fix block '{blockName}': entry '{entry.Name}' rejected the token field; retrying with max_completion_tokens");
                            continue;
                        }
                        throw Fail(entry, blockName, VoiceFixFailureKind.EntryFault, detail);
                    }
                    if (IsContextLength(error))
                    {
                        throw Fail(
                            entry,
                            blockName,
                            VoiceFixFailureKind.EntryFault,
                            $"the prompt exceeded the model context window ({detail})");
                    }
                    throw Fail(entry, blockName, VoiceFixFailureKind.EntryFault, detail);
                case 401:
                case 403:
                case 404:
                case 413:
                    throw Fail(entry, blockName, VoiceFixFailureKind.EntryFault, detail);
                case 429:
                    if (response.RetryAfter is { } wait)
                    {
                        if (wait > MaxRetryAfter)
                        {
                            throw Fail(
                                entry,
                                blockName,
                                VoiceFixFailureKind.RateLimited,
                                $"the retry deadline of {wait.TotalSeconds:0.###} s exceeds 120 s ({detail})",
                                retryAfter: wait);
                        }
                        if (transientRetried || sends >= MaxHttpSends)
                        {
                            throw Fail(entry, blockName, VoiceFixFailureKind.TransientExhausted, detail);
                        }
                        transientRetried = true;
                        report($"voice-fix block '{blockName}': rate limited on entry '{entry.Name}'; waiting {wait.TotalSeconds:0.###} s and 1 s before retrying");
                        await _delay(wait + RetryAfterSlack, cancellation);
                        continue;
                    }
                    if (IsSpend(error))
                    {
                        throw Fail(entry, blockName, VoiceFixFailureKind.SpendLimit, detail);
                    }
                    await RetryTransientAsync($"429 without Retry-After ({detail})");
                    continue;
                case 500:
                case 502:
                case 503:
                case 504:
                case 529:
                    await RetryTransientAsync($"HTTP {(int)response.Status} ({detail})");
                    continue;
                default:
                    throw Fail(entry, blockName, VoiceFixFailureKind.EntryFault, detail);
            }
        }
    }

    private async Task<VoiceFixWireResponse> SendAsync(
        VoiceFixWire wire,
        VoiceFixEntry entry,
        VoiceFixRung rung,
        VoiceFixTokenField tokenField,
        string systemPrefix,
        string userBlock,
        CancellationToken cancellation)
    {
        using HttpRequestMessage request = wire.Request(entry, rung, tokenField, systemPrefix, userBlock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        attempt.CancelAfter(_attemptTimeout);
        using HttpResponseMessage response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseContentRead, attempt.Token);
        string payload = await response.Content.ReadAsStringAsync(attempt.Token);
        return wire.Read(response.StatusCode, payload) with { RetryAfter = RetryAfterOf(response) };
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } header)
        {
            return null;
        }
        if (header.Delta is { } delta)
        {
            return delta;
        }
        if (header.Date is { } date)
        {
            TimeSpan wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        return null;
    }

    private static bool Mentions(VoiceFixWireError error, params string[] names) =>
        names.Any(name =>
            Contains(error.Type, name)
            || Contains(error.Code, name)
            || Contains(error.Message, name));

    private static bool Contains(string? value, string name) =>
        value is not null && value.Contains(name, StringComparison.OrdinalIgnoreCase);

    private static bool IsContextLength(VoiceFixWireError error) =>
        Contains(error.Code, "context_length_exceeded")
        || Contains(error.Code, "prompt is too long")
        || Contains(error.Message, "context_length_exceeded")
        || Contains(error.Message, "prompt is too long");

    private static bool IsSpend(VoiceFixWireError error) =>
        (error.Code is not null && SpendCodes.Contains(error.Code))
        || (error.Type is not null && SpendCodes.Contains(error.Type));

    private static string Detail(HttpStatusCode status, VoiceFixWireError error)
    {
        var parts = new List<string> { $"HTTP {(int)status} ({status})" };
        if (!string.IsNullOrEmpty(error.Type))
        {
            parts.Add($"type={error.Type}");
        }
        if (!string.IsNullOrEmpty(error.Code))
        {
            parts.Add($"code={error.Code}");
        }
        if (!string.IsNullOrEmpty(error.Message))
        {
            parts.Add($"message={error.Message}");
        }
        return string.Join("; ", parts);
    }

    private static TimeSpan Jitter() =>
        TimeSpan.FromMilliseconds(Random.Shared.Next(0, (int)MaxJitter.TotalMilliseconds));

    private static string UsageLine(
        VoiceFixEntry entry,
        string blockName,
        VoiceFixRung rung,
        VoiceFixWireReply reply,
        int attempts) =>
        $"voice-fix block '{blockName}': usage entry={entry.Name} rung={(rung == VoiceFixRung.Schema ? "schema" : "prompt-only")} prompt={reply.PromptTokens} completion={reply.CompletionTokens} cache_read={reply.CacheReadTokens} attempts={attempts}";

    private static VoiceFixFailedException Fail(
        VoiceFixEntry entry,
        string blockName,
        VoiceFixFailureKind kind,
        string reason,
        TimeSpan? retryAfter = null) =>
        new(entry.Name, blockName, reason, kind, retryAfter);
}
