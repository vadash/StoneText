using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The offline rate gate at the online-analysis seam: an unlimited start, cooldown parking
/// with a one-second margin, longest-deadline wins on overlap, one-slot collapse while
/// tripped, and one slot reopened per clean call up to the ceiling.
/// </summary>
public sealed class RateLimitGateTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class FakeTime
    {
        public DateTimeOffset Now = Start;
    }

    private static RateLimitGate Gate(
        FakeTime time,
        List<TimeSpan>? sleeps = null,
        Func<TimeSpan, CancellationToken, Task>? sleeper = null,
        int ceiling = 32)
    {
        return new RateLimitGate(
            () => time.Now,
            sleeper ?? ((delay, _) => { time.Now += delay; sleeps?.Add(delay); return Task.CompletedTask; }),
            ceiling);
    }

    [Fact]
    public void Starts_unlimited_with_zero_cooldown()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        Assert.Equal(double.PositiveInfinity, gate.CurrentLimit);
        Assert.Equal(0, gate.CooldownRemainingMs);
    }

    [Fact]
    public void Null_retry_after_parks_61s_and_collapses_limit_to_1()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        gate.NoteRateLimit(null);

        Assert.Equal(1, gate.CurrentLimit);
        Assert.Equal(61_000, gate.CooldownRemainingMs);
    }

    [Fact]
    public void Explicit_retry_after_is_honored_plus_the_1s_margin()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        gate.NoteRateLimit(5_000);

        Assert.Equal(6_000, gate.CooldownRemainingMs);
    }

    [Fact]
    public void Bogus_retry_after_is_clamped_to_601s()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        gate.NoteRateLimit(10_000_000);

        Assert.Equal(601_000, gate.CooldownRemainingMs);
    }

    [Fact]
    public void Non_positive_retry_after_falls_back_to_61s()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        gate.NoteRateLimit(-5);

        Assert.Equal(61_000, gate.CooldownRemainingMs);
    }

    [Fact]
    public void Shorter_overlap_never_shortens_the_first_deadline_but_a_longer_one_extends_it()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);
        gate.NoteRateLimit(null);

        time.Now += TimeSpan.FromSeconds(10);
        gate.NoteRateLimit(5_000);

        Assert.Equal(51_000, gate.CooldownRemainingMs);

        gate.NoteRateLimit(300_000);

        Assert.Equal(301_000, gate.CooldownRemainingMs);
    }

    [Fact]
    public async Task Wait_turn_parks_past_the_deadline()
    {
        var time = new FakeTime();
        var sleeps = new List<TimeSpan>();
        RateLimitGate gate = Gate(time, sleeps);
        gate.NoteRateLimit(null);

        await gate.WaitTurnAsync(CancellationToken.None);

        Assert.Single(sleeps);
        Assert.Equal(TimeSpan.FromMilliseconds(61_000), sleeps[0]);
        Assert.Equal(0, gate.CooldownRemainingMs);
    }

    [Fact]
    public async Task Wait_turn_reloops_when_a_concurrent_429_extends_the_deadline()
    {
        var time = new FakeTime();
        var sleeps = new List<TimeSpan>();
        int calls = 0;
        RateLimitGate? gate = null;
        gate = Gate(time, sleeper: (delay, _) =>
        {
            calls++;
            if (calls == 1)
            {
                time.Now += TimeSpan.FromSeconds(10);
                gate!.NoteRateLimit(120_000);
            }
            else
            {
                time.Now += delay;
            }
            sleeps.Add(delay);
            return Task.CompletedTask;
        });
        gate!.NoteRateLimit(null);

        await gate!.WaitTurnAsync(CancellationToken.None);

        Assert.Equal(2, calls);
        Assert.Equal(TimeSpan.FromMilliseconds(61_000), sleeps[0]);
        Assert.Equal(0, gate!.CooldownRemainingMs);
    }

    [Fact]
    public async Task Wait_turn_throws_when_cancelled()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => gate.WaitTurnAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Successes_climb_one_slot_per_call_up_to_the_ceiling_then_stop()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time, ceiling: 3);
        gate.NoteRateLimit(null);

        gate.NoteSuccess();
        Assert.Equal(2, gate.CurrentLimit);
        gate.NoteSuccess();
        Assert.Equal(3, gate.CurrentLimit);
        gate.NoteSuccess();
        Assert.Equal(3, gate.CurrentLimit);
    }

    [Fact]
    public void Successes_are_ignored_while_unlimited()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);

        gate.NoteSuccess();

        Assert.Equal(double.PositiveInfinity, gate.CurrentLimit);
    }

    [Fact]
    public void Set_ceiling_snaps_a_tripped_limit_down_to_the_new_ceiling()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);
        gate.NoteRateLimit(null);
        gate.NoteSuccess();
        gate.NoteSuccess();

        gate.SetCeiling(2);

        Assert.Equal(2, gate.CurrentLimit);
        gate.NoteSuccess();
        Assert.Equal(2, gate.CurrentLimit);
    }

    [Fact]
    public void Slots_allow_only_1_in_flight_while_tripped_and_reopen_as_the_limit_climbs()
    {
        var time = new FakeTime();
        RateLimitGate gate = Gate(time);
        gate.NoteRateLimit(null);

        Assert.True(gate.TryEnterSlot());
        Assert.False(gate.TryEnterSlot());
        gate.ReleaseSlot();

        gate.NoteSuccess();
        Assert.True(gate.TryEnterSlot());
        Assert.True(gate.TryEnterSlot());
        Assert.False(gate.TryEnterSlot());
        gate.ReleaseSlot();
        gate.ReleaseSlot();
    }
}
