using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Everything the launch sequence holds: validated config, the machine's processor topology read
/// once at startup, plus the two lifetime handles. The App roots this object statically for the
/// whole process lifetime, which keeps the handles safe from finalization; the OS reclaims both
/// handles when the process dies, orderly or crashed.
/// </summary>
public sealed class BootstrapEnvironment(
    AppConfig config, ProcessorTopology topology, SessionMutex session, DataRootLock dataLock)
{
    public AppConfig Config { get; } = config;

    /// <summary>
    /// The physical-core layout plans are derived from. Read once here and never re-read: a child
    /// launch must not walk the topology, and the layout does not change under a running app.
    /// </summary>
    public ProcessorTopology Topology { get; } = topology;

    public SessionMutex Session { get; } = session;

    public DataRootLock DataLock { get; } = dataLock;
}
