using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Everything the launch sequence holds: validated config plus the two lifetime handles. The App
/// roots this object statically for the whole process lifetime, which keeps the handles safe from
/// finalization; the OS reclaims both handles when the process dies, orderly or crashed.
/// </summary>
public sealed class BootstrapEnvironment(AppConfig config, SessionMutex session, DataRootLock dataLock)
{
    public AppConfig Config { get; } = config;

    public SessionMutex Session { get; } = session;

    public DataRootLock DataLock { get; } = dataLock;
}
