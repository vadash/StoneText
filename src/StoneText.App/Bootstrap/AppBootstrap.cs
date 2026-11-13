using StoneText.App.Logging;
using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Strict launch order: session mutex, then config validation, then the exclusive DATA-root lock,
/// then the process logger, then the processor topology read once for the whole run. Book work is
/// only touched after all of them succeeded; every failure names its cause and exits.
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

        // Installed once the data root is held, so this run's log has one owner and one folder.
        // Failures before this point log beside the executable; failures after it keep this sink
        // installed and ReportFatal flushes it.
        AppLog.Install(AppLog.Create(config, config.DataRoot));

        ProcessorTopology topology;
        try
        {
            // Once, here: every later plan is a pure function over this record, so no child
            // launch walks the topology and no two launches can disagree about the layout.
            topology = ProcessorTopology.Read();
        }
        catch
        {
            dataLock.Dispose();
            session.Dispose();
            throw;
        }

        ApplicationFolder folder;
        try
        {
            // The one application-folder read: every provider path and staged runtime fact is
            // answered from this record, so no module below the root reads an ambient directory.
            folder = ApplicationFolder.Open(appDirectory);
        }
        catch
        {
            dataLock.Dispose();
            session.Dispose();
            throw;
        }

        return new BootstrapEnvironment(
            config, topology, session, dataLock, folder);
    }
}
