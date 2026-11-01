namespace StoneText.App.Previews;

/// <summary>
/// The one ordering rule between the user's click and the background warm-up: while a user
/// preview owns a recording, warm-up starts no new item. The user's synthesis is never
/// cancelled by the gate, because warm-up checks it before each item rather than pre-empting
/// one; a user preview therefore goes ahead of warm-up after warm-up's current item finishes.
/// A scope releases exactly once, so a double dispose cannot end another preview's turn.
/// </summary>
internal sealed class PreviewWorkPriority
{
    private readonly object _gate = new();

    private int _activeUsers;
    private TaskCompletionSource? _idle;

    /// <summary>True while at least one user preview owns the gate.</summary>
    public bool IsUserActive
    {
        get
        {
            lock (_gate)
                return _activeUsers > 0;
        }
    }

    /// <summary>
    /// Marks one user preview as active until the returned scope is disposed. A preview holds
    /// the scope for its whole miss synthesis, so warm-up cannot start an item beside it.
    /// </summary>
    public IDisposable BeginUser()
    {
        lock (_gate)
            _activeUsers++;
        return new UserScope(this);
    }

    /// <summary>
    /// Completes immediately when no user preview is active, otherwise when the last active one
    /// ends. The wait is cancellable, so a stopped warm-up pass leaves it at once.
    /// </summary>
    public Task WaitForUserAsync(CancellationToken cancellation)
    {
        Task idle;
        lock (_gate)
        {
            if (_activeUsers == 0)
                return Task.CompletedTask;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            idle = _idle.Task;
        }
        return idle.WaitAsync(cancellation);
    }

    private void EndUser()
    {
        TaskCompletionSource? idle;
        lock (_gate)
        {
            if (_activeUsers == 0)
                return;
            _activeUsers--;
            if (_activeUsers > 0)
                return;
            idle = _idle;
            _idle = null;
        }
        idle?.TrySetResult();
    }

    /// <summary>One user preview's ownership; disposing it ends that preview's turn once.</summary>
    private sealed class UserScope(PreviewWorkPriority owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.EndUser();
        }
    }
}
