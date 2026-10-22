using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Strict launch order: session mutex, then config validation, then the exclusive DATA-root lock.
/// Book work is only touched after all three succeeded; every failure names its cause and exits.
/// </summary>
public static class AppBootstrap
{
    public static BootstrapEnvironment Run(string appDirectory)
    {
        SessionMutex session = SessionMutex.Acquire();

        AppConfig config;
        try
        {
            config = ConfigStore.Load(appDirectory);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        DataRootLock dataLock;
        try
        {
            dataLock = DataRootLock.Acquire(config.DataRoot);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        return new BootstrapEnvironment(config, session, dataLock);
    }
}
