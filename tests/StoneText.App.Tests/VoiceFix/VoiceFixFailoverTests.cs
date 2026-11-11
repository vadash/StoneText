using System.Net;
using System.Net.Http;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

/// <summary>
/// The fix-up pass at its failover seam: ordered entries, whole-block replay, short rate-limit
/// waits versus long parks, the immediate spend abort, deterministic abort lists that never sleep,
/// the cancellable countdown before an exhausted list replays, and the pre-call input-limit skip.
/// The HTTP client is the scripted one, so each entry's reply is the test's, not a provider's.
/// </summary>
public sealed class VoiceFixFailoverTests
{
    [Fact]
    public async Task An_entry_fault_replays_the_whole_block_on_the_next_entry()
    {
        using var harness = new Harness(
            ScriptedReply.Json(HttpStatusCode.Unauthorized, "{}"),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);
        var log = new List<string>();

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster, log.Add);
        await pass.RunAsync(draft, null, CancellationToken.None);

        Assert.True(draft.IsComplete);
        Assert.Equal("backup", pass.EntryName);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Equal(harness.Requests[0].Body, harness.Requests[1].Body);
        Assert.Equal("Bearer test-key", harness.Requests[0].Authorization);
        Assert.Equal("Bearer backup-key", harness.Requests[1].Authorization);
        Assert.Contains(log, line => line.Contains("moving to the next entry", StringComparison.Ordinal));
        Assert.Empty(harness.ReplayWaits);
        Assert.Empty(harness.ClientDelay.Waits);
    }

    [Fact]
    public async Task A_short_retry_after_waits_on_the_same_entry_without_failing_over()
    {
        using var harness = new Harness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError("rate_limit_error", "rate_limit_exceeded", "Slow down."),
                retryAfter: TimeSpan.FromSeconds(30)),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);

        VoiceFixPass pass = harness.Pass([Primary()], prefix, roster);
        await pass.RunAsync(draft, null, CancellationToken.None);

        Assert.True(draft.IsComplete);
        Assert.Equal(TimeSpan.FromSeconds(31), Assert.Single(harness.ClientDelay.Waits));
        Assert.Equal(2, harness.Requests.Count);
        Assert.All(harness.Requests, request => Assert.Equal("Bearer test-key", request.Authorization));
        Assert.Empty(harness.ReplayWaits);
    }

    [Fact]
    public async Task A_long_retry_after_parks_the_entry_and_the_rest_of_the_pass_skips_it()
    {
        using var harness = new Harness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError("rate_limit_error", "rate_limit_exceeded", "Slow down."),
                retryAfter: TimeSpan.FromSeconds(300)),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block, blocks: 2);
        var log = new List<string>();

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster, log.Add);
        await pass.RunAsync(draft, null, CancellationToken.None);

        Assert.True(draft.IsComplete);
        Assert.Equal("backup", pass.EntryName);
        Assert.Equal(3, harness.Requests.Count);
        Assert.Equal("Bearer test-key", harness.Requests[0].Authorization);
        Assert.Equal("Bearer backup-key", harness.Requests[1].Authorization);
        Assert.Equal("Bearer backup-key", harness.Requests[2].Authorization);
        Assert.Contains(log, line => line.Contains("parking it and moving on", StringComparison.Ordinal));
        Assert.Empty(harness.ReplayWaits);
    }

    [Fact]
    public async Task A_spend_code_aborts_at_once_and_names_the_entry_and_condition()
    {
        using var harness = new Harness(
            ScriptedReply.Json(
                HttpStatusCode.TooManyRequests,
                VoiceFixTestData.OpenAiError(
                    "insufficient_quota", "credit_balance_exhausted", "Your credit balance is too low.")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster);
        VoiceFixAbortException failure = await Assert.ThrowsAsync<VoiceFixAbortException>(
            () => pass.RunAsync(draft, null, CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("credit_balance_exhausted", failure.Message, StringComparison.Ordinal);
        Assert.Single(harness.Requests);
        Assert.Empty(harness.ReplayWaits);
        Assert.False(draft.IsComplete);
    }

    [Fact]
    public async Task A_deterministic_list_aborts_without_sleeping_and_names_every_entry()
    {
        using var harness = new Harness(
            ScriptedReply.Json(HttpStatusCode.Unauthorized, "{}"),
            ScriptedReply.Json(HttpStatusCode.NotFound, "{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster);
        VoiceFixAbortException failure = await Assert.ThrowsAsync<VoiceFixAbortException>(
            () => pass.RunAsync(draft, null, CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("backup", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, harness.Requests.Count);
        Assert.Empty(harness.ReplayWaits);
        Assert.Empty(harness.ClientDelay.Waits);
        Assert.False(draft.IsComplete);
    }

    [Fact]
    public async Task Exhausted_retryable_entries_count_down_then_replay_the_ordered_list()
    {
        using var harness = new Harness(
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "{}"),
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "{}"),
            ScriptedReply.Json(HttpStatusCode.ServiceUnavailable, "{}"),
            ScriptedReply.Json(HttpStatusCode.ServiceUnavailable, "{}"),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);
        var reports = new Reports();

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster);
        await pass.RunAsync(draft, reports, CancellationToken.None);

        Assert.True(draft.IsComplete);
        Assert.Equal("primary", pass.EntryName);
        Assert.Equal(5, harness.Requests.Count);
        Assert.Equal("Bearer test-key", harness.Requests[^1].Authorization);
        Assert.Equal(VoiceFixPass.ReplayDelay, harness.ReplayWaits.Aggregate(TimeSpan.Zero, (total, wait) => total + wait));
        VoiceFixProgress countdown = reports.Values.First(report => report.Phase == VoiceFixPassPhase.Waiting);
        Assert.Equal(VoiceFixPass.ReplayDelay, countdown.RetryIn!.Value);
        Assert.StartsWith("Retrying in 10:00", countdown.RailText, StringComparison.Ordinal);
        Assert.Contains("retrying in 10:00", countdown.PaneText, StringComparison.Ordinal);
        Assert.Equal(VoiceFixPassPhase.Running, reports.Values[^1].Phase);
    }

    [Fact]
    public async Task Cancel_during_the_countdown_ends_the_pass_at_once()
    {
        using var harness = new Harness(
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "{}"),
            ScriptedReply.Json(HttpStatusCode.InternalServerError, "{}"),
            ScriptedReply.Json(HttpStatusCode.BadGateway, "{}"),
            ScriptedReply.Json(HttpStatusCode.BadGateway, "{}"))
        {
            HoldReplay = true,
        };
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);
        using var cancellation = new CancellationTokenSource();

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster);
        Task<VoiceFixDraft> run = pass.RunAsync(draft, null, cancellation.Token);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (harness.ReplayWaits.Count == 0)
            await Task.Delay(10, deadline.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(draft.IsComplete);
    }

    [Fact]
    public async Task An_undersized_entry_is_skipped_before_any_http_call()
    {
        using var harness = new Harness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[]")));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block);
        int estimate = VoiceFixPass.EstimatePromptTokens(block, prefix);
        var log = new List<string>();

        VoiceFixEntry undersized = Primary() with { MaxInputTokens = estimate - 1 };
        VoiceFixPass pass = harness.Pass([undersized, Backup()], prefix, roster, log.Add);
        await pass.RunAsync(draft, null, CancellationToken.None);

        Assert.True(estimate > 3000);
        Assert.True(draft.IsComplete);
        Assert.Equal("backup", pass.EntryName);
        RecordedRequest request = Assert.Single(harness.Requests);
        Assert.Equal("Bearer backup-key", request.Authorization);
        Assert.Contains(log, line => line.Contains("skipping entry 'primary'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_later_block_failure_keeps_the_validated_blocks_and_replays_only_that_block()
    {
        using var harness = new Harness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("""[{"i": 1, "code": "12"}]""")),
            ScriptedReply.Json(HttpStatusCode.Unauthorized, "{}"),
            ScriptedReply.Json(HttpStatusCode.NotFound, "{}"));
        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixTestData.Plan();
        VoiceFixDraft draft = Draft(block, blocks: 2);

        VoiceFixPass pass = harness.Pass([Primary(), Backup()], prefix, roster);
        VoiceFixAbortException failure = await Assert.ThrowsAsync<VoiceFixAbortException>(
            () => pass.RunAsync(draft, null, CancellationToken.None));

        Assert.Equal(1, draft.ResumeBlockIndex);
        Assert.Equal(1, draft.Corrections);
        Assert.Equal(3, harness.Requests.Count);
        Assert.Equal(harness.Requests[1].Body, harness.Requests[2].Body);
        Assert.Contains("block", failure.Message, StringComparison.Ordinal);
    }

    private static VoiceFixEntry Primary() => VoiceFixTestData.OpenAiEntry();

    private static VoiceFixEntry Backup() =>
        VoiceFixTestData.OpenAiEntry() with { Name = "backup", Key = "backup-key" };

    private static VoiceFixDraft Draft(VoiceFixUserBlock block, int blocks = 1)
    {
        var chapter = new Chapter(0, "Text/ch01.xhtml", block.Text, "Arrival");
        return new VoiceFixDraft(Enumerable.Range(0, blocks)
            .Select(index => new VoiceFixPlannedBlock(
                chapter, index, block, 0, block.Text.Length, block.Text.Length, [], []))
            .ToArray());
    }

    private sealed class Harness : IDisposable
    {
        private readonly HttpClient _http;

        internal Harness(params ScriptedReply[] replies)
        {
            Handler = new ScriptedHttpHandler(replies);
            _http = new HttpClient(Handler);
            Client = new VoiceFixClient(_http, VoiceFixClient.AttemptTimeout, ClientDelay.Wait);
        }

        internal ScriptedHttpHandler Handler { get; }

        internal DelayRecorder ClientDelay { get; } = new();

        internal VoiceFixClient Client { get; }

        internal DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch;

        internal List<TimeSpan> ReplayWaits { get; } = [];

        internal bool HoldReplay { get; init; }

        internal List<RecordedRequest> Requests => Handler.Requests;

        internal VoiceFixPass Pass(
            IReadOnlyList<VoiceFixEntry> entries,
            string prefix,
            IReadOnlySet<string> roster,
            Action<string>? log = null) =>
            new(entries, Client, prefix, roster, log, Wait, () => Now, VoiceFixPass.ReplayDelay);

        internal async Task Wait(TimeSpan wait, CancellationToken cancellation)
        {
            ReplayWaits.Add(wait);
            Now += wait;
            if (HoldReplay)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }

        public void Dispose() => _http.Dispose();
    }

    private sealed class Reports : IProgress<VoiceFixProgress>
    {
        internal List<VoiceFixProgress> Values { get; } = [];

        public void Report(VoiceFixProgress value) => Values.Add(value);
    }
}
