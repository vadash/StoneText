using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Everything the launch sequence holds: validated config, the machine's processor topology read
/// once at startup, and the located application folder, plus the two lifetime handles. The App roots
/// this object statically for the whole process
/// lifetime, which keeps the handles safe from finalization; the OS reclaims both handles when the
/// process dies, orderly or crashed.
/// </summary>
public sealed class BootstrapEnvironment
{
    internal BootstrapEnvironment(
        AppConfig config,
        ProcessorTopology topology,
        SessionMutex session,
        DataRootLock dataLock,
        ApplicationFolder folder)
    {
        Config = config;
        Topology = topology;
        Session = session;
        DataLock = dataLock;
        Folder = folder;
    }

    public AppConfig Config { get; }

    /// <summary>
    /// The physical-core layout plans are derived from. Read once here and never re-read: a child
    /// launch must not walk the topology, and the layout does not change under a running app.
    /// </summary>
    public ProcessorTopology Topology { get; }

    public SessionMutex Session { get; }

    public DataRootLock DataLock { get; }

    /// <summary>
    /// The application folder opened at startup: every later path and runtime fact comes from
    /// here instead of an ambient base-directory read.
    /// </summary>
    internal ApplicationFolder Folder { get; }
}
