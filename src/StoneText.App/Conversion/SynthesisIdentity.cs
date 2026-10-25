using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Persistence;

namespace StoneText.App.Conversion;

/// <summary>
/// The synthesis identity frozen with the checkpoint: everything that decides the audio bytes.
/// A change to any field mid-conversion means the run would mix profiles, so the run stops with a
/// mismatch instead of committing audio the checkpoint does not describe.
/// </summary>
internal sealed record SynthesisIdentity(
    string ProviderId,
    int ChunkLimitCharacters,
    string OutputProfile,
    string PackageRevision,
    string RuntimeRevision,
    int ProviderCapacity)
{
    public const string EdgeProviderId = "edge";

    public const string OutputProfileValue = "mp3/24000hz/mono/96000bps";

    public const string UnpublishedRevision = "unpublished";

    /// <summary>
    /// Captures the identity the run must hold. The package revision comes from the live catalog
    /// and the runtime revision from the worker bundle manifest; both read "unpublished" when the
    /// corresponding artifact is absent, never a guessed value.
    /// </summary>
    public static SynthesisIdentity Capture(
        EdgeCatalogResult? catalog, IEdgeSpeechProvider? provider, int requestedConcurrency)
    {
        int capacity = provider is EdgeProvider edge
            ? edge.Describe().UsableConcurrency
            : Math.Min(requestedConcurrency, EdgeProvider.MaxUsableConcurrency);
        return new SynthesisIdentity(
            EdgeProviderId,
            EdgeProvider.ChunkLimitCharacters,
            OutputProfileValue,
            catalog?.SourceRevision ?? UnpublishedRevision,
            CurrentRuntimeRevision(),
            capacity);
    }

    /// <summary>
    /// The first audio-affecting field that differs, with both values, or null when the audio
    /// identity matches. Provider capacity is scheduling only, so a reopened conversion may change
    /// its request count without changing the bytes it commits.
    /// </summary>
    public (string Field, string Expected, string Actual)? AudioDifference(SynthesisIdentity other)
    {
        if (ProviderId != other.ProviderId)
            return ("provider_id", ProviderId, other.ProviderId);
        if (ChunkLimitCharacters != other.ChunkLimitCharacters)
            return ("chunk_limit_characters", Invariant(ChunkLimitCharacters), Invariant(other.ChunkLimitCharacters));
        if (OutputProfile != other.OutputProfile)
            return ("output_profile", OutputProfile, other.OutputProfile);
        if (PackageRevision != other.PackageRevision)
            return ("package_revision", PackageRevision, other.PackageRevision);
        if (RuntimeRevision != other.RuntimeRevision)
            return ("runtime_revision", RuntimeRevision, other.RuntimeRevision);
        return null;
    }

    /// <summary>The first field that differs, including scheduling capacity, or null.</summary>
    public (string Field, string Expected, string Actual)? Difference(SynthesisIdentity other) =>
        AudioDifference(other)
        ?? (ProviderCapacity != other.ProviderCapacity
            ? ("provider_capacity", Invariant(ProviderCapacity), Invariant(other.ProviderCapacity))
            : null);

    private static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// "sha256:&lt;hex&gt;" over the worker bundle manifest when it sits beside the executable,
    /// otherwise "unpublished". The manifest is the bundle's own identity, so a swapped bundle
    /// changes this value.
    /// </summary>
    private static string CurrentRuntimeRevision()
    {
        string manifest = Path.Combine(AppContext.BaseDirectory, WorkerAssets.ManifestFileName);
        return File.Exists(manifest) ? "sha256:" + AtomicFile.Sha256HexOfFile(manifest) : UnpublishedRevision;
    }
}
