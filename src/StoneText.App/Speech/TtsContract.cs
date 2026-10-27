namespace StoneText.App.Speech;

/// <summary>
/// The provider-neutral synthesis seam the casting UI drives: the static description, the
/// catalog read, and one chunk synthesized into a caller-owned path. Each adapter reports its
/// own identity and policy; nothing in the contract names a provider.
/// </summary>
public interface ITtsProvider
{
    TtsProviderDescription Describe();

    TtsCatalogResult Catalog(CancellationToken cancellation);

    TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation);
}

/// <summary>
/// The reason a TTS operation failed, exactly five provider-domain categories; every failure is
/// visible and never reads as success. Cancellation is not a failure: it is its own outcome.
/// </summary>
public enum TtsFailureCategory
{
    /// <summary>The provider or its network service was unreachable.</summary>
    ProviderUnavailable,

    /// <summary>The chosen voice is missing or unusable at the service.</summary>
    VoiceUnusable,

    /// <summary>The request or its settings are invalid or unsupported; rejected, never translated.</summary>
    InvalidRequest,

    /// <summary>The service produced no valid audio; partial output is discarded.</summary>
    Synthesis,

    /// <summary>Writing the local output failed.</summary>
    LocalOutput,
}

/// <summary>The transport-side failure kinds of the worker IPC, orthogonal to the provider's
/// five TTS failure categories: a malformed worker response is a broken worker, not a TTS
/// outcome the provider could classify.</summary>
public enum TtsFailureKind
{
    /// <summary>The worker reported a provider-domain failure (carries a <see cref="TtsFailureCategory"/>).</summary>
    WorkerReported,

    MalformedResponse,

    VersionMismatch,

    PrematureEof,

    WorkerExited,

    SpawnFailed,

    JobAssignmentFailed,
}

/// <summary>A visible TTS failure at the provider seam; the message names the cause and carries
/// the worker's native reason. Package exception text never surfaces as the contract.</summary>
public sealed class TtsFailedException(string message, TtsFailureKind kind, TtsFailureCategory? category = null) : Exception(message)
{
    public TtsFailureKind Kind { get; } = kind;

    public TtsFailureCategory? Category { get; } = category;
}

/// <summary>
/// One catalog retrieval: the normalized records, the source revision they came from, the
/// retrieval time, and the caller-side stale flag. During an outage the caller keeps the last
/// success marked stale; staleness never establishes online availability.
/// </summary>
public sealed record TtsCatalogResult(
    IReadOnlyList<VoiceCatalogRecord> Records,
    string SourceRevision,
    DateTimeOffset RetrievedAt,
    bool IsStale = false)
{
    /// <summary>Marks this catalog as stale after a refresh outage; records are unchanged.</summary>
    public TtsCatalogResult AsStale() => this with { IsStale = true };
}

/// <summary>The TTS provider description: stable id, online requirement, the application chunk
/// limit, usable concurrency (configured capacity capped at the policy maximum), the supported
/// synthesis controls (none in v1), and availability with a reason.</summary>
public sealed record TtsProviderDescription(
    string ProviderId,
    bool OnlineRequired,
    int ChunkLimitCharacters,
    int UsableConcurrency,
    IReadOnlyList<string> SupportedControls,
    bool Available,
    string? AvailabilityReason);

/// <summary>
/// Synthesis settings. v1 supports provider defaults only; any non-default value is rejected as
/// an invalid request, never ignored or translated into an invented equivalent.
/// </summary>
public sealed record TtsSynthesisSettings
{
    public static readonly TtsSynthesisSettings Default = new();

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Rate { get; init; }

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Volume { get; init; }

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Pitch { get; init; }
}

/// <summary>One synthesis request: a provider-qualified voice, one text chunk within the chunk
/// limit, and the caller-owned temporary destination path.</summary>
public sealed record TtsSynthesisRequest(VoiceReference Voice, string Text, string DestinationPath);

/// <summary>
/// A completed native synthesis: the actual provider-qualified voice, the MP3 container at
/// 24 kHz mono with the 96 kbps target, and the measured duration of the committed file.
/// </summary>
public sealed record TtsSynthesisResult(
    VoiceReference Voice,
    string OutputPath,
    string Container,
    int SampleRateHz,
    int Channels,
    int TargetBitrateBps,
    double DurationSeconds);
