namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts rate gate as a pure offline throttle: a 429 collapses concurrency to one
/// in-flight slot and parks waiters past the deadline with a one-second margin, overlapping
/// 429s converge on the longest deadline, and each clean call reopens one slot up to the
/// ceiling. The gate is shared by a wave's concurrent calls, so one lock covers the cooldown
/// deadline, limit, success streak, and in-flight count; the parking await stays outside it.
/// Time and sleep are injected so tests script the clock without wall-clock waits.
/// </summary>
public sealed class RateLimitGate
{
    private const long SafetyMarginMs = 1_000;
    private const long DefaultCooldownMs = 60_000;
    private const long MaxCooldownMs = 600_000;
    private const int SuccessesPerStep = 1;
    private const int DefaultCeiling = 32;

    private readonly object _lock = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleeper;
    private TaskCompletionSource? _changed;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;
    private double _limit = double.PositiveInfinity;
    private int _ceiling;
    private int _successStreak;
    private int _inFlight;

    /// <summary>
    /// Creates a gate with scripted time and sleep seams for offline tests.
    /// </summary>
    /// <param name="clock">The current time; defaults to real UTC time.</param>
    /// <param name="sleeper">The parking delay; defaults to <see cref="Task.Delay"/>.</param>
    /// <param name="ceiling">The highest concurrency recovery may climb back to.</param>
    public RateLimitGate(
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? sleeper = null,
        int ceiling = DefaultCeiling)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _sleeper = sleeper ?? Task.Delay;
        _ceiling = Math.Max(1, ceiling);
    }

    /// <summary>Current allowed concurrency; <see cref="double.PositiveInfinity"/> until the first 429.</summary>
    public double CurrentLimit
    {
        get
        {
            lock (_lock)
                return _limit;
        }
    }

    /// <summary>Milliseconds left on the current cooldown; zero when not rate-limited.</summary>
    public long CooldownRemainingMs
    {
        get
        {
            lock (_lock)
                return (long)Math.Max(0, (_cooldownUntil - _clock()).TotalMilliseconds);
        }
    }

    /// <summary>
    /// Trips the gate: collapses concurrency to one slot and parks callers until the deadline.
    /// A null or non-positive retry delay falls back to the default cooldown, a hostile delay
    /// is clamped to the maximum, and a deadline shorter than the active one keeps the old one.
    /// </summary>
    /// <param name="retryAfterMs">The server retry delay in milliseconds, or null when absent.</param>
    public void NoteRateLimit(long? retryAfterMs)
    {
        lock (_lock)
        {
            long requested = retryAfterMs.HasValue && retryAfterMs.Value > 0
                ? retryAfterMs.Value
                : DefaultCooldownMs;
            long waitMs = Math.Min(requested, MaxCooldownMs) + SafetyMarginMs;
            DateTimeOffset deadline = _clock() + TimeSpan.FromMilliseconds(waitMs);
            _limit = 1;
            _successStreak = 0;
            if (deadline > _cooldownUntil)
            {
                _cooldownUntil = deadline;
            }
        }
        SignalWaiters();
    }

    /// <summary>
    /// Records a clean call; reopens one slot per clean call while tripped, stopping at the ceiling.
    /// </summary>
    public void NoteSuccess()
    {
        lock (_lock)
        {
            if (double.IsPositiveInfinity(_limit))
            {
                return;
            }
            _successStreak++;
            if (_successStreak < SuccessesPerStep)
            {
                return;
            }
            _successStreak = 0;
            if (_limit >= _ceiling)
            {
                return;
            }
            _limit = Math.Min(_limit + 1, _ceiling);
        }
        SignalWaiters();
    }

    /// <summary>
    /// Declares the configured concurrency ceiling; a tripped limit above it snaps down at once.
    /// </summary>
    /// <param name="next">The new ceiling, clamped to at least one.</param>
    public void SetCeiling(int next)
    {
        bool changed = false;
        lock (_lock)
        {
            int clipped = Math.Max(1, next);
            _ceiling = clipped;
            if (!double.IsPositiveInfinity(_limit) && _limit > clipped)
            {
                _limit = clipped;
                changed = true;
            }
        }
        if (changed)
        {
            SignalWaiters();
        }
    }

    /// <summary>
    /// Parks the caller until the current cooldown expires, re-reading the deadline after each
    /// wait so a concurrent 429 that extends it parks again instead of slipping through early.
    /// </summary>
    /// <param name="cancellationToken">The wait cancellation.</param>
    public async Task WaitTurnAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            long remaining = CooldownRemainingMs;
            if (remaining <= 0)
            {
                return;
            }
            await _sleeper(TimeSpan.FromMilliseconds(remaining), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes one in-flight slot when fewer than <see cref="CurrentLimit"/> are held.
    /// </summary>
    /// <returns>True when the slot was taken; false when the gate is full.</returns>
    public bool TryEnterSlot()
    {
        lock (_lock)
        {
            if (_inFlight < _limit)
            {
                _inFlight++;
                return true;
            }
            return false;
        }
    }

    /// <summary>Releases one held in-flight slot.</summary>
    public void ReleaseSlot()
    {
        lock (_lock)
        {
            if (_inFlight > 0)
            {
                _inFlight--;
            }
        }
        SignalWaiters();
    }

    /// <summary>
    /// Waits until a slot may be available; returns at once when a slot already frees under the lock
    /// so a release between <see cref="TryEnterSlot"/> and this wait is never lost.
    /// </summary>
    internal async Task WaitForSlotChangeAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_lock)
        {
            if (_inFlight < _limit)
            {
                return;
            }
            _changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            task = _changed.Task;
        }
        await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void SignalWaiters()
    {
        TaskCompletionSource? signal;
        lock (_lock)
        {
            signal = _changed;
            _changed = null;
        }
        signal?.TrySetResult();
    }
}
