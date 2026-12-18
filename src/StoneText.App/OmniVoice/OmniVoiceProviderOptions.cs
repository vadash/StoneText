using StoneText.App.Phonon;

namespace StoneText.App.OmniVoice;

/// <summary>
/// Runtime wiring for the OmniVoice provider: the resident worker interpreter and script, the
/// number of resident workers, the staged model home and snapshot revision, the pinned catalog,
/// the child environment, the IPC time budgets, and the one bounded CUDA question. Tests stage
/// fixture paths and a scripted probe; the application stages the bundle paths.
/// </summary>
internal sealed record OmniVoiceProviderOptions
{
    public required string PythonExecutable { get; init; }

    public required string WorkerScript { get; init; }

    public required string WorkingDirectory { get; init; }

    /// <summary>The Hugging Face home the staged model snapshot sits under: models/huggingface.</summary>
    public required string ModelHome { get; init; }

    /// <summary>The model commit the staged snapshot names, or null when the manifest carries none.</summary>
    public required string? ModelRevision { get; init; }

    /// <summary>The revision of the provider's own worker manifest section.</summary>
    public required string RuntimeRevision { get; init; }

    /// <summary>The custom voice area root the merged catalog reads, or null for no custom voices.</summary>
    public string? CustomVoiceAreaRoot { get; init; }

    /// <summary>The pinned catalog, or null for catalog.jsonl beside the worker script.</summary>
    public string? CatalogPath { get; init; }

    public IReadOnlyDictionary<string, string> ChildEnvironment { get; init; } =
        new Dictionary<string, string>();

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a cancelled request waits for the worker's cooperative cancelled answer
    /// before the resident session is hard-terminated.</summary>
    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long an idle resident worker waits for its next request before the provider retires
    /// it. A later request starts a fresh worker process in its own kill-on-close job.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a resident worker may serve after creation. The provider retires an expired worker
    /// at the end of its request, so the next chunk starts a fresh process. Tests shorten this to
    /// prove the replacement without waiting for the production 30 minutes.
    /// </summary>
    public TimeSpan WorkerLifetime { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>The one bounded CUDA question; tests script its answer.</summary>
    public IComputeCapabilityProbe CapabilityProbe { get; init; } = NvidiaSmiComputeCapabilityProbe.Instance;

    /// <summary>
    /// How many resident worker sessions the provider may run at once, one protocol conversation
    /// each. A request takes an idle session and leaves it resident for the next request.
    /// </summary>
    public int WorkerCount { get; init; } = 2;

    public string CatalogFile =>
        CatalogPath ?? Path.Combine(Path.GetDirectoryName(WorkerScript) ?? "", "catalog.jsonl");

    /// <summary>
    /// The staged snapshot the worker loads, as the bundle lays it out: the Hugging Face cache
    /// names the model repository and the checkpoint commit is the snapshot folder.
    /// </summary>
    public string SnapshotDirectory => string.IsNullOrWhiteSpace(ModelRevision)
        ? ""
        : Path.Combine(
            ModelHome,
            "hub",
            "models--k2-fsa--OmniVoice",
            "snapshots",
            ModelRevision);
}
