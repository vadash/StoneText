using System.Text.Json.Serialization;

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

    /// <summary>
    /// Disposes the provider's resident workers, so the next request starts a fresh one. A
    /// provider that holds no resident workers does nothing. The provider stays usable after the
    /// call.
    /// </summary>
    void ReleaseWorkers()
    {
    }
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
/// One catalog retrieval: the normalized records, the source revision they came from, and the
/// retrieval time. Freshness is deliberately absent — a catalog is a statement about which voices
/// exist, and the cast reads it as such however old it is.
/// </summary>
public sealed record TtsCatalogResult(
    IReadOnlyList<VoiceCatalogRecord> Records,
    string SourceRevision,
    DateTimeOffset RetrievedAt);

/// <summary>
/// One provider's native audio format: the container it writes, the sample rate and channel count
/// of the written file, and the shape that container carries — a target bitrate for a frame-coded
/// container such as MP3, a sample width for a PCM container such as WAV. It is provider data, so
/// the conversion stores a chunk in the container named here instead of holding a container of its
/// own. The container is the file extension and the measured shape is what recovery validates
/// against, so it must be the format the provider really writes.
/// </summary>
public sealed record TtsAudioFormat
{
    public TtsAudioFormat(
        string container,
        int sampleRateHz,
        int channels,
        int? targetBitrateBps = null,
        int? bitsPerSample = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        if (container.Length > 16 || !container.All(IsContainerCharacter))
        {
            throw new ArgumentException(
                $"'{container}' is not a container name: use up to 16 lowercase letters, digits, or underscores.",
                nameof(container));
        }
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sampleRateHz, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(channels, 0);
        if (targetBitrateBps is <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetBitrateBps), targetBitrateBps, "A target bitrate is positive.");
        if (bitsPerSample is <= 0 || (bitsPerSample is { } bits && bits % 8 != 0))
            throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample, "A sample width is whole bytes.");
        if (targetBitrateBps is null && bitsPerSample is null)
        {
            throw new ArgumentException(
                "A native format names a target bitrate, a sample width, or both.", nameof(targetBitrateBps));
        }
        Container = container;
        SampleRateHz = sampleRateHz;
        Channels = channels;
        TargetBitrateBps = targetBitrateBps;
        BitsPerSample = bitsPerSample;
    }

    /// <summary>The container name, which is also the native file extension without its dot.</summary>
    public string Container { get; }

    public int SampleRateHz { get; }

    public int Channels { get; }

    /// <summary>The target bitrate of a frame-coded container; null when the container has none.</summary>
    public int? TargetBitrateBps { get; }

    /// <summary>The sample width of a PCM container; null when the container has no samples.</summary>
    public int? BitsPerSample { get; }

    /// <summary>The channel count as the profile spells it: mono, stereo, or the counted width.</summary>
    [JsonIgnore]
    public string ChannelLabel => Channels switch
    {
        1 => "mono",
        2 => "stereo",
        _ => $"{Channels}ch",
    };

    /// <summary>The native file extension, dot included, for a file this format describes.</summary>
    [JsonIgnore]
    public string FileExtension => "." + Container;

    /// <summary>
    /// The profile string a checkpoint records for this format, for example
    /// <c>mp3/24000hz/mono/96000bps</c> or <c>wav/24000hz/mono/16bit</c>. It carries exactly the
    /// facts this format states, so two different formats never share one profile.
    /// </summary>
    [JsonIgnore]
    public string Profile
    {
        get
        {
            var segments = new List<string>(5) { Container, $"{SampleRateHz}hz", ChannelLabel };
            if (TargetBitrateBps is { } bitrate)
                segments.Add($"{bitrate}bps");
            if (BitsPerSample is { } bits)
                segments.Add($"{bits}bit");
            return string.Join("/", segments);
        }
    }

    private static bool IsContainerCharacter(char value) =>
        char.IsAsciiLetterLower(value) || char.IsAsciiDigit(value) || value == '_';
}

/// <summary>
/// The policy facts a provider declares about retry and fallback: whether its failures may be
/// retried, whether its voices may serve as a fallback voice, and whether a cast that uses it
/// requires fallback voices. <see cref="None"/> is the policy of a provider that declares
/// nothing: its failures are never retried, its voices are never a fallback voice, and a cast
/// using it never requires fallback rows. Nothing infers these facts from network access.
/// </summary>
public sealed record TtsProviderPolicy(
    bool FailureMayBeRetried,
    bool MayServeAsFallback,
    bool RequiresFallbackVoices)
{
    /// <summary>The policy of a provider that declares nothing.</summary>
    public static TtsProviderPolicy None { get; } = new(false, false, false);
}

/// <summary>The TTS provider description: stable id, online requirement, the application chunk
/// limit, the native audio format the provider writes, the device the provider runs on (null when
/// it has none), the runtime revision its synthesis identity records, usable concurrency (how many
/// requests the provider runs at once), the supported synthesis controls (rate and speed
/// where the provider declares them),
/// availability with a reason, and the retry and fallback facts the provider declares.
/// <see cref="OnlineRequired"/> is a fact about network access only. <see cref="Policy"/> is the
/// provider's own declaration of whether its failures may be retried, whether its voices may
/// serve as a fallback voice, and whether a cast using it requires fallback voices; nothing
/// infers policy from <see cref="OnlineRequired"/>. <see cref="Available"/> and
/// <see cref="AvailabilityReason"/> are the provider's own startup declaration that it can
/// synthesize here, with one user-visible reason when it cannot. They combine the staged asset
/// check with the one bounded compute capability question the CUDA device mode asks, never device
/// enumeration or a benchmark. The catalog refresh, cast readiness, and the casting screen read
/// this one answer.</summary>
public sealed record TtsProviderDescription(
    string ProviderId,
    bool OnlineRequired,
    int ChunkLimitCharacters,
    TtsAudioFormat NativeFormat,
    string? Device,
    string RuntimeRevision,
    int UsableConcurrency,
    IReadOnlyList<string> SupportedControls,
    bool Available,
    string? AvailabilityReason,
    TtsProviderPolicy Policy);

/// <summary>
/// Synthesis settings. Speed is the one supported control: a factor in 0.85..1.25, spelled
/// either as <see cref="Speed"/> or as a percent <see cref="Rate"/> such as "+10%". A factor of
/// 1.0 or null is the provider default and behaves exactly as no setting. Volume and pitch stay
/// unsupported, and an out-of-range or malformed speed is rejected as an invalid request by the
/// provider, never ignored or translated into an invented equivalent.
/// </summary>
public sealed record TtsSynthesisSettings
{
    internal const double MinSpeed = 0.85;

    internal const double MaxSpeed = 1.25;

    public static readonly TtsSynthesisSettings Default = new();

    /// <summary>Provider-default when null. A percent such as "+10%" or "-15%", or a plain
    /// factor such as "1.1"; only the 0.85..1.25 band resolves.</summary>
    public string? Rate { get; init; }

    /// <summary>Provider-default when null; any value is unsupported.</summary>
    public string? Volume { get; init; }

    /// <summary>Provider-default when null; any value is unsupported.</summary>
    public string? Pitch { get; init; }

    /// <summary>The per-role speed factor in 0.85..1.25; null or 1.0 is the provider default.</summary>
    public double? Speed { get; init; }

    /// <summary>
    /// The one speed factor these settings name, from <see cref="Speed"/> first and then the
    /// percent or plain-factor <see cref="Rate"/>, or null when neither names one. False when a
    /// named factor is malformed or outside 0.85..1.25, so the caller rejects it instead of
    /// guessing at the intent.
    /// </summary>
    public bool TryEffectiveSpeed(out double? factor)
    {
        factor = null;
        if (Speed is { } speed)
        {
            if (!double.IsFinite(speed) || speed < MinSpeed || speed > MaxSpeed)
                return false;
            factor = speed;
            return true;
        }
        if (Rate is null)
            return true;
        string text = Rate.Trim();
        if (text.EndsWith('%'))
        {
            if (!double.TryParse(
                    text[..^1],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double percent))
                return false;
            double fromPercent = 1.0 + (percent / 100.0);
            if (fromPercent < MinSpeed || fromPercent > MaxSpeed)
                return false;
            factor = fromPercent;
            return true;
        }
        if (!double.TryParse(
                text,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double plain)
            || plain < MinSpeed
            || plain > MaxSpeed)
            return false;
        factor = plain;
        return true;
    }
}

/// <summary>One synthesis request: a provider-qualified voice, one text chunk within the chunk
/// limit, the caller-owned temporary destination path, and the optional per-attempt facts a
/// provider uses to keep one voice consistent across chunks and to explore a new sample on a
/// retry. Attempt 0 is the normal synthesis; a retry or regeneration names a later attempt.</summary>
public sealed record TtsSynthesisRequest(
    VoiceReference Voice,
    string Text,
    string DestinationPath,
    int AttemptIndex = 0,
    string? TextHash = null,
    string? AnchorDirectory = null,
    string? Language = null);

/// <summary>
/// A completed native synthesis: the actual provider-qualified voice, the native format of the
/// written file, and the measured duration of the committed file. The result is the provider's
/// declaration; the conversion measures the file itself and rejects a declaration that disagrees.
/// </summary>
public sealed record TtsSynthesisResult(
    VoiceReference Voice,
    string OutputPath,
    TtsAudioFormat Format,
    double DurationSeconds);
