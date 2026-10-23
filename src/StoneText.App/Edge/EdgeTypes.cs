namespace StoneText.App.Edge;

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
public enum EdgeFailureKind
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

/// <summary>A visible Edge failure at the provider seam; the message names the cause and carries
/// the worker's native reason. Package exception text never surfaces as the contract.</summary>
public sealed class EdgeFailedException(string message, EdgeFailureKind kind, TtsFailureCategory? category = null) : Exception(message)
{
    public EdgeFailureKind Kind { get; } = kind;

    public TtsFailureCategory? Category { get; } = category;

    public string ProviderId => EdgeProvider.ProviderId;
}

/// <summary>
/// Provider-qualified voice identity. The canonical provider id "edge" plus the service
/// ShortName; display names, accents, and paths are never identity.
/// </summary>
public sealed record VoiceReference(string Provider, string VoiceId);

/// <summary>Metadata gender of a catalog voice; unknown metadata stays unknown.</summary>
public enum VoiceGender
{
    Unknown,

    Male,

    Female,
}

/// <summary>Normalized English accent of a catalog voice: en-US→US, en-GB→UK, everything else
/// unknown. Never inferred from names, descriptions, or catalog group names.</summary>
public enum VoiceAccent
{
    Unknown,

    Us,

    Uk,
}

/// <summary>
/// One normalized catalog voice: reference, built-in origin, display name, optional
/// description, metadata gender, normalized accent, provenance/source revision, and
/// availability with a problem reason. There is no age field by contract.
/// </summary>
public sealed record VoiceCatalogRecord(
    VoiceReference Reference,
    bool BuiltIn,
    string DisplayName,
    string? Description,
    VoiceGender Gender,
    VoiceAccent Accent,
    string? SourceRevision,
    bool Available,
    string? ProblemReason);

/// <summary>
/// One catalog retrieval: the normalized records, the source revision they came from, the
/// retrieval time, and the caller-side stale flag. During an outage the caller keeps the last
/// success marked stale; staleness never establishes online availability.
/// </summary>
public sealed record EdgeCatalogResult(
    IReadOnlyList<VoiceCatalogRecord> Records,
    string SourceRevision,
    DateTimeOffset RetrievedAt,
    bool IsStale = false)
{
    /// <summary>Marks this catalog as stale after a refresh outage; records are unchanged.</summary>
    public EdgeCatalogResult AsStale() => this with { IsStale = true };
}

/// <summary>The Edge provider description: stable id, online requirement, the application chunk
/// limit, usable concurrency (configured capacity capped at the policy maximum), the supported
/// synthesis controls (none in v1), and availability with a reason.</summary>
public sealed record EdgeProviderDescription(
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
public sealed record EdgeSynthesisSettings
{
    public static readonly EdgeSynthesisSettings Default = new();

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Rate { get; init; }

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Volume { get; init; }

    /// <summary>Provider-default when null; any value is rejected in v1.</summary>
    public string? Pitch { get; init; }
}

/// <summary>One synthesis request: a provider-qualified voice, one text chunk within the chunk
/// limit, and the caller-owned temporary destination path.</summary>
public sealed record EdgeSynthesisRequest(VoiceReference Voice, string Text, string DestinationPath);

/// <summary>
/// A completed native synthesis: the actual provider-qualified voice, the MP3 container at
/// 24 kHz mono with the 96 kbps target, and the measured duration of the committed file.
/// </summary>
public sealed record EdgeSynthesisResult(
    VoiceReference Voice,
    string OutputPath,
    string Container,
    int SampleRateHz,
    int Channels,
    int TargetBitrateBps,
    double DurationSeconds);
