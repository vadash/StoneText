using StoneText.App.Conversion;
using StoneText.App.ProcessControl;

namespace StoneText.App.Phonon;

/// <summary>
/// Local Phonon wiring: the staged runtime folder that holds ptts.exe, its checkpoint, and the
/// pinned voice catalogue, plus the launch plan every child runs under and the hard deadline one
/// chunk may take. The file names inside the runtime are pinned by the bundle manifest, so they are
/// defaults here rather than settings; a test overrides one to exercise a missing asset.
/// </summary>
internal sealed record PhononProviderOptions
{
    /// <summary>The staged runtime folder, which is also the child's working directory.</summary>
    public required string RuntimeDirectory { get; init; }

    /// <summary>Which core each child is pinned to and how many threads it may run there.</summary>
    public required ChildLaunchPlan LaunchPlan { get; init; }

    /// <summary>One chunk's hard deadline. Expiry kills the child and fails the chunk.</summary>
    public TimeSpan Deadline { get; init; } = TimeSpan.FromMinutes(10);

    public string ExecutableName { get; init; } = "ptts.exe";

    public string ModelDirectory { get; init; } = "model";

    public string ModelWeights { get; init; } = "model.q8.gguf";

    /// <summary>The catalogue file inside the runtime, or a path to one staged elsewhere.</summary>
    public string CatalogFileName { get; init; } = "voices.jsonl";

    public string Language { get; init; } = "en";

    public string Device { get; init; } = "cpu";

    public string Quantization { get; init; } = "q8_0";

    /// <summary>
    /// The catalogue's provenance, recorded on every row it yields. Phonon ships its voices with the
    /// runtime, so this stays "unpublished" until the bundle build stamps the pinned revision.
    /// </summary>
    public string SourceRevision { get; init; } = SynthesisIdentity.UnpublishedRevision;

    /// <summary>The voices directory inside the runtime, relative to the runtime folder.</summary>
    private const string VoicesDirectory = "voices";

    public string ExecutablePath => Path.Combine(RuntimeDirectory, ExecutableName);

    public string ModelPath => Path.Combine(RuntimeDirectory, ModelDirectory);

    public string WeightsPath => Path.Combine(ModelPath, ModelWeights);

    public string CatalogPath =>
        Path.IsPathRooted(CatalogFileName) ? CatalogFileName : Path.Combine(RuntimeDirectory, CatalogFileName);

    /// <summary>
    /// The <c>--voice-catalog</c> value. ptts looks the voice up in a JSONL file or in the folder
    /// holding one, so a catalogue inside the runtime is named by its folder and one staged
    /// elsewhere is named by its own path.
    /// </summary>
    public string VoiceCatalogArgument =>
        Path.IsPathRooted(CatalogFileName) ? CatalogFileName : RuntimeDirectory;

    /// <summary>The voice's weights asset, which a catalogued voice must have to be synthesized.</summary>
    public string VoiceAssetPath(string voiceId) =>
        Path.Combine(RuntimeDirectory, VoicesDirectory, voiceId + ".safetensors");
}
