using StoneText.App.Bootstrap;

namespace StoneText.App.ProcessControl;

/// <summary>
/// Session-scoped singleton mutex held for the whole app lifetime. It covers every StoneText copy
/// and DATA choice in one Windows login session; it is not machine-wide and there is no
/// window-activation IPC. Ownership, not existence, decides refusal: an open unowned handle or a
/// mutex abandoned by a crashed owner is not a running instance. The refusal message is
/// user-visible contract text.
/// </summary>
public sealed class SessionMutex : IDisposable
{
    public const string AlreadyRunningMessage = "StoneText is already running";

    public const string MutexName = @"Local\StoneText.Main";

    private readonly Mutex _mutex;

    private SessionMutex(Mutex mutex) => _mutex = mutex;

    public static SessionMutex Acquire()
    {
        var mutex = new Mutex(initiallyOwned: false, name: MutexName);
        try
        {
            try
            {
                if (!mutex.WaitOne(TimeSpan.Zero))
                {
                    // The mutex exists and another copy owns it; we never owned it and must not
                    // release it.
                    throw new BootstrapFailedException(AlreadyRunningMessage);
                }
            }
            catch (AbandonedMutexException)
            {
                // A previous owner terminated without releasing; the OS handed ownership to this
                // call, which is exactly the crash-release contract.
            }
            return new SessionMutex(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Releases on the acquiring thread. When the mutex was never acquired (or the caller's thread
    /// differs) the release is a no-op; the OS reclaims the mutex when the handle closes.
    /// </summary>
    public void Dispose()
    {
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }
        _mutex.Dispose();
    }
}
