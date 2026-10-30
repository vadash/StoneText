using StoneText.App.Conversion;
using StoneText.App.ProcessControl;

namespace StoneText.App.Phonon;

/// <summary>
/// Local Phonon wiring: the staged runtime variant that holds ptts.exe, its checkpoint, and the
/// pinned voice catalogue, plus the launch plan every child runs under and the hard deadline one
/// chunk may take. The file names inside the runtime are pinned by the bundle manifest, so they
/// live on <see cref="PhononRuntimeVariant"/> rather than here.
/// </summary>
internal sealed record PhononProviderOptions
{
    /// <summary>The runtime variant this provider synthesizes with.</summary>
    public required PhononRuntimeVariant Variant { get; init; }

    /// <summary>Which core each child is pinned to and how many threads it may run there.</summary>
    public required ChildLaunchPlan LaunchPlan { get; init; }

    /// <summary>One chunk's hard deadline. Expiry kills the child and fails the chunk.</summary>
    public TimeSpan Deadline { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The catalogue file inside the runtime, or a path to one staged elsewhere.</summary>
    public string CatalogFileName { get; init; } = "voices.jsonl";

    public string Language { get; init; } = "en";

    /// <summary>
    /// The catalogue's provenance, recorded on every row it yields. Phonon ships its voices with the
    /// runtime, so this stays "unpublished" until the bundle build stamps the pinned revision.
    /// </summary>
    public string SourceRevision { get; init; } = SynthesisIdentity.UnpublishedRevision;

    /// <summary>The voices directory inside the runtime, relative to the runtime folder.</summary>
    private const string VoicesDirectory = "voices";

    public string CatalogPath => Path.IsPathRooted(CatalogFileName)
        ? CatalogFileName
        : Path.Combine(Variant.RuntimeDirectory, CatalogFileName);

    /// <summary>
    /// The <c>--voice-catalog</c> value. ptts looks the voice up in a JSONL file or in the folder
    /// holding one, so a catalogue inside the runtime is named by its folder and one staged
    /// elsewhere is named by its own path.
    /// </summary>
    public string VoiceCatalogArgument =>
        Path.IsPathRooted(CatalogFileName) ? CatalogPath : Variant.RuntimeDirectory;

    /// <summary>The voice's weights asset, which a catalogued voice must have to be synthesized.</summary>
    public string VoiceAssetPath(string voiceId) =>
        Path.Combine(Variant.RuntimeDirectory, VoicesDirectory, voiceId + ".safetensors");
}
