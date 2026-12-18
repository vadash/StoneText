using System.Diagnostics;
using StoneText.App.ProcessControl;

namespace StoneText.App.WorkerClient;

/// <summary>
/// One bounded pool of resident workers shared by providers: request slots gate concurrent
/// requests, idle workers are reused until their idle timeout or maximum lifetime retires them,
/// and a release generation retires idle workers immediately and rented ones when their request
/// returns. The worker factory owns the provider-specific job, transport, launch facts, and
/// protocol version; the pool owns only lifecycle and scheduling.
/// </summary>
internal sealed class ResidentWorkerPool : IDisposable
{
    private readonly object _lane = new();

    // Waiters can still be blocked when Dispose runs, and SemaphoreSlim has no kernel handle
    // unless AvailableWaitHandle is read, so the request semaphore and lifetime source stay
    // undisposed: disposing them mid-wait is what would surface ObjectDisposedException.
    private readonly SemaphoreSlim _requests;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Queue<ResidentWorker> _idle = new();
    private readonly HashSet<ResidentWorker> _rented = [];
    private readonly Func<long, ResidentWorker> _newWorker;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeSpan _workerLifetime;
    private readonly string _disposedMessage;
    private long _generation;
    private Timer? _idleTimer;
    private bool _disposed;

    public ResidentWorkerPool(
        int concurrency,
        TimeSpan idleTimeout,
        TimeSpan workerLifetime,
        string disposedMessage,
        Func<long, ResidentWorker> newWorker)
    {
        int workers = Math.Max(1, concurrency);
        _requests = new SemaphoreSlim(workers, workers);
        _idleTimeout = idleTimeout;
        _workerLifetime = workerLifetime;
        _disposedMessage = disposedMessage;
        _newWorker = newWorker;
    }

    /// <summary>
    /// Waits for one of the pool's request slots. A disposed pool cancels the wait instead of
    /// disposing the semaphore under a waiter, so Dispose never surfaces ObjectDisposedException
    /// to a thread waiting for capacity.
    /// </summary>
    public void WaitForRequestSlot(CancellationToken cancellation)
    {
        lock (_lane)
        {
            if (_disposed)
                throw DisposedError(cancellation);
        }
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellation, _lifetime.Token);
        try
        {
            _requests.Wait(linked.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw DisposedError(cancellation);
        }
    }

    /// <summary>
    /// Disposes idle resident workers so the next request starts a fresh one, and retires every
    /// rented worker so it is disposed when its in-flight request returns. The pool stays usable.
    /// </summary>
    public void ReleaseWorkers()
    {
        ResidentWorker[] idle;
        lock (_lane)
        {
            _generation++;
            CancelIdleTimerLocked();
            idle = [.. _idle];
            _idle.Clear();
        }
        foreach (ResidentWorker worker in idle)
            worker.Dispose();
    }

    public void Dispose()
    {
        ResidentWorker[] idle;
        lock (_lane)
        {
            if (_disposed)
                return;
            _disposed = true;
            _generation++;
            CancelIdleTimerLocked();
            idle = [.. _idle];
            _idle.Clear();
        }
        _lifetime.Cancel();
        foreach (ResidentWorker worker in idle)
            worker.Dispose();
    }

    /// <summary>
    /// Takes a worker for one request: an idle one first, otherwise a new resident worker in the
    /// current generation. An expired idle worker is retired outside the lock. A new worker spawns
    /// lazily on its first send, so renting costs no process start.
    /// </summary>
    public ResidentWorker Rent()
    {
        List<ResidentWorker> retired = [];
        ResidentWorker rented;
        lock (_lane)
        {
            if (_disposed)
                throw DisposedError(CancellationToken.None);
            long now = Stopwatch.GetTimestamp();
            rented = null!;
            while (_idle.Count > 0)
            {
                ResidentWorker idle = _idle.Dequeue();
                if (Retired(idle, now))
                {
                    retired.Add(idle);
                    continue;
                }
                idle.IdleSince = 0;
                _rented.Add(idle);
                rented = idle;
                break;
            }
            if (rented is null)
            {
                rented = _newWorker(_generation);
                _rented.Add(rented);
            }
        }
        foreach (ResidentWorker worker in retired)
            worker.Dispose();
        return rented;
    }

    /// <summary>
    /// Ends one request: a worker from a released generation or one that expired is disposed
    /// outside the lock, otherwise it returns to the idle queue and schedules the idle timer, then
    /// the request slot frees. A disposed pool disposes its returned worker and does not release a
    /// slot no waiter may use.
    /// </summary>
    public void EndRequest(ResidentWorker? worker)
    {
        ResidentWorker? retired = null;
        lock (_lane)
        {
            if (worker is not null)
                _rented.Remove(worker);
            if (_disposed)
            {
                retired = worker;
            }
            else
            {
                if (worker is not null)
                {
                    if (worker.Generation != _generation || Retired(worker, Stopwatch.GetTimestamp()))
                    {
                        retired = worker;
                    }
                    else
                    {
                        worker.IdleSince = Stopwatch.GetTimestamp();
                        _idle.Enqueue(worker);
                        ScheduleIdleTimerLocked();
                    }
                }
                _requests.Release();
            }
        }
        retired?.Dispose();
    }

    private OperationCanceledException DisposedError(CancellationToken cancellation) =>
        new(_disposedMessage, cancellation);

    /// <summary>True once a worker has reached its configured lifetime since creation.</summary>
    private bool Expired(ResidentWorker worker) => worker.Age.Elapsed >= _workerLifetime;

    /// <summary>True once an idle worker has waited past the idle timeout or its maximum age.</summary>
    private bool Retired(ResidentWorker worker, long now) =>
        Expired(worker)
        || (worker.IdleSince != 0
            && Stopwatch.GetElapsedTime(worker.IdleSince, now) >= _idleTimeout);

    /// <summary>Schedules one idle sweep at the earliest idle or lifetime deadline of a queued worker.</summary>
    private void ScheduleIdleTimerLocked()
    {
        if (_disposed)
            return;
        if (_idle.Count == 0)
        {
            _idleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }
        long now = Stopwatch.GetTimestamp();
        TimeSpan wait = TimeSpan.MaxValue;
        foreach (ResidentWorker worker in _idle)
        {
            TimeSpan idle = worker.IdleSince == 0
                ? _idleTimeout
                : _idleTimeout - Stopwatch.GetElapsedTime(worker.IdleSince, now);
            TimeSpan age = _workerLifetime - worker.Age.Elapsed;
            if (idle < wait)
                wait = idle;
            if (age < wait)
                wait = age;
        }
        if (wait < TimeSpan.Zero)
            wait = TimeSpan.Zero;
        _idleTimer ??= new Timer(static state => ((ResidentWorkerPool)state!).SweepIdle(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _idleTimer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Retires idle workers whose idle timeout or lifetime elapsed, disposing them outside the lock.</summary>
    private void SweepIdle()
    {
        List<ResidentWorker> retired = [];
        lock (_lane)
        {
            if (_disposed || _idle.Count == 0)
                return;
            long now = Stopwatch.GetTimestamp();
            int count = _idle.Count;
            for (int index = 0; index < count; index++)
            {
                ResidentWorker worker = _idle.Dequeue();
                if (Retired(worker, now))
                    retired.Add(worker);
                else
                    _idle.Enqueue(worker);
            }
            ScheduleIdleTimerLocked();
        }
        foreach (ResidentWorker worker in retired)
            worker.Dispose();
    }

    private void CancelIdleTimerLocked()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
    }
}

/// <summary>One resident worker: the kill-on-close job its children join and the protocol
/// conversation over it. Closing either kills the child, so both are disposed together.</summary>
internal sealed class ResidentWorker(JobObject job, ResidentWorkerClient client, long generation) : IDisposable
{
    private int _disposed;

    public ResidentWorkerClient Client { get; } = client;

    /// <summary>The provider's release generation when this worker was created; a later
    /// release retires it when its request returns.</summary>
    public long Generation { get; } = generation;

    /// <summary>Time since the provider created this worker; the process starts lazily.</summary>
    public Stopwatch Age { get; } = Stopwatch.StartNew();

    /// <summary>Stopwatch timestamp of the most recent return to the idle queue, or 0 while rented.</summary>
    public long IdleSince { get; set; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Client.Dispose();
        job.Dispose();
    }
}
