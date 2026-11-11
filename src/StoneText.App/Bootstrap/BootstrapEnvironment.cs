using StoneText.App.Persistence;
using StoneText.App.ProcessControl;
using StoneText.App.VoiceFix;

namespace StoneText.App.Bootstrap;

/// <summary>
/// Everything the launch sequence holds: validated config, the machine's processor topology read
/// once at startup, the located application folder, the LLM entries read once from the provider
/// env, plus the two lifetime handles. The App roots this object statically for the whole process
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
        ApplicationFolder folder,
        IReadOnlyList<VoiceFixEntry> voiceFixEntries)
    {
        Config = config;
        Topology = topology;
        Session = session;
        DataLock = dataLock;
        Folder = folder;
        VoiceFixEntries = voiceFixEntries;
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

    /// <summary>
    /// The LLM entries read once from the env file beside the executable, in failover order.
    /// Empty is the offline default: no fix-up pass is offered and conversion uses the BookNLP
    /// voices unchanged.
    /// </summary>
    internal IReadOnlyList<VoiceFixEntry> VoiceFixEntries { get; }
}
