using System.Text;
using System.Text.Json;
using StoneText.App.ProcessControl;

namespace StoneText.App.Edge;

/// <summary>Runtime wiring for the Edge provider: the worker interpreter/script (fixture or
/// shipped bundle), the child environment, the configured engine concurrency, and the IPC time
/// budgets. Tests stage fixture paths; the application stages the bundle paths.</summary>
public sealed record EdgeProviderOptions
{
    public required string PythonExecutable { get; init; }

    public required string WorkerScript { get; init; }

    public string WorkerArguments { get; init; } = "";

    public required string WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> ChildEnvironment { get; init; } =
        new Dictionary<string, string>();

    /// <summary>The configured engine concurrency (AppConfig.EdgeConcurrency); the provider
    /// reports it capped at the policy maximum.</summary>
    public int ConfiguredConcurrency { get; init; }

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The speech-provider seam the casting UI drives: the catalog and one synthesis operation.
/// <see cref="EdgeProvider"/> is the production binding; tests bind recording or routing
/// decorators over it.
/// </summary>
public interface IEdgeSpeechProvider
{
    EdgeCatalogResult Catalog(CancellationToken cancellation);

    EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation);
}

/// <summary>
/// The application-facing Edge TTS provider: Describe, Catalog, and Synthesize over one-shot
/// Edge worker processes. Voice identity is provider-qualified; settings beyond the provider
/// defaults are rejected, never translated; every failure is a typed category that preserves
/// the provider id and the native reason; cancellation is its own outcome.
/// </summary>
public sealed class EdgeProvider : IEdgeSpeechProvider
{
    public const string ProviderId = "edge";

    /// <summary>The application chunk-limit policy: 2,000 Unicode characters per chunk. This is
    /// StoneText policy, not a service byte guarantee; the service may split further.</summary>
    public const int ChunkLimitCharacters = 2000;

    /// <summary>The concurrency capacity the provider reports regardless of configuration.</summary>
    public const int MaxUsableConcurrency = 2;

    public const string OutputContainer = "mp3";
    public const int OutputSampleRateHz = 24000;
    public const int OutputChannels = 1;
    public const int OutputTargetBitrateBps = 96000;

    private readonly EdgeProviderOptions _options;

    public EdgeProvider(EdgeProviderOptions options) => _options = options;

    /// <summary>
    /// Static provider description. Availability reflects the local worker assets only: Edge is
    /// online-required, and no local check can certify the online service.
    /// </summary>
    public EdgeProviderDescription Describe()
    {
        bool pythonPresent = File.Exists(_options.PythonExecutable);
        bool scriptPresent = File.Exists(_options.WorkerScript);
        string? reason = (pythonPresent, scriptPresent) switch
        {
            (true, true) => null,
            (false, _) => $"the Edge worker interpreter is missing: {_options.PythonExecutable}",
            (_, false) => $"the Edge worker script is missing: {_options.WorkerScript}",
        };
        return new EdgeProviderDescription(
            ProviderId,
            OnlineRequired: true,
            ChunkLimitCharacters,
            UsableConcurrency: Math.Min(_options.ConfiguredConcurrency, MaxUsableConcurrency),
            SupportedControls: [],
            Available: reason is null,
            AvailabilityReason: reason);
    }

    /// <summary>
    /// Lists the live service catalog as normalized records. Refresh is the same operation; on
    /// an outage it fails visibly with a typed category, and the caller keeps its last success
    /// marked stale.
    /// </summary>
    public EdgeCatalogResult Catalog(CancellationToken cancellation)
    {
        string correlationId = NewCorrelationId();
        EdgeWorkerOutcome outcome = RunWorker(
            requestLine: EdgeProtocol.CatalogRequest(correlationId),
            correlationId,
            committedResultFile: null,
            cancellation);
        EdgeProtocol.EdgeWorkerEvent done = outcome.DoneEvent;
        if (done.Voices is not { ValueKind: JsonValueKind.Array })
        {
            throw new EdgeFailedException(
                $"Edge worker reported catalog completion without a voice list. {TailOrEmpty(outcome)}",
                EdgeFailureKind.MalformedResponse);
        }
        string sourceRevision = done.SourceRevision ?? "";
        var records = new List<VoiceCatalogRecord>();
        foreach (JsonElement voice in done.Voices.Value.EnumerateArray())
            records.Add(NormalizeVoice(voice, sourceRevision));
        return new EdgeCatalogResult(records, sourceRevision, DateTimeOffset.Now);
    }

    /// <summary>
    /// Synthesizes one text chunk into the caller-owned destination path. Non-default settings,
    /// foreign voice references, and out-of-limit text are rejected as invalid requests before
    /// any worker starts. The result declares the actual voice and the native output format.
    /// </summary>
    public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
    {
        if (request.Voice.Provider != ProviderId)
        {
            throw new EdgeFailedException(
                $"Edge synthesis needs an edge voice reference, got provider '{request.Voice.Provider}'.",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (settings != EdgeSynthesisSettings.Default)
        {
            throw new EdgeFailedException(
                $"Edge synthesis supports provider defaults only in v1; unsupported settings: {DescribeSettings(settings)}.",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new EdgeFailedException(
                "Edge synthesis needs a nonempty text chunk.",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (ScalarCount(request.Text) > ChunkLimitCharacters)
        {
            throw new EdgeFailedException(
                $"Edge text chunk is {ScalarCount(request.Text)} Unicode characters; the chunk limit is {ChunkLimitCharacters}.",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }

        string correlationId = NewCorrelationId();
        EdgeWorkerOutcome outcome = RunWorker(
            requestLine: EdgeProtocol.SynthesizeRequest(correlationId, request.Voice.VoiceId, request.Text, request.DestinationPath),
            correlationId,
            committedResultFile: request.DestinationPath,
            cancellation);

        double duration = outcome.DoneEvent.DurationSeconds ?? 0;
        if (duration <= 0)
        {
            throw new EdgeFailedException(
                $"Edge worker reported completion without a positive measured duration. {TailOrEmpty(outcome)}",
                EdgeFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
        }
        return new EdgeSynthesisResult(
            request.Voice,
            request.DestinationPath,
            OutputContainer,
            OutputSampleRateHz,
            OutputChannels,
            OutputTargetBitrateBps,
            duration);
    }

    private EdgeWorkerOutcome RunWorker(string requestLine, string correlationId, string? committedResultFile, CancellationToken cancellation)
    {
        using var job = JobObject.CreateKillOnClose();
        var client = new EdgeWorkerClient(job);
        var options = new EdgeWorkerRunOptions
        {
            PythonExecutable = _options.PythonExecutable,
            WorkerScript = _options.WorkerScript,
            WorkerArguments = _options.WorkerArguments,
            WorkingDirectory = _options.WorkingDirectory,
            ChildEnvironment = _options.ChildEnvironment,
            RequestLine = requestLine,
            CorrelationId = correlationId,
            CommittedResultFile = committedResultFile,
            HandshakeTimeout = _options.HandshakeTimeout,
            TotalTimeout = _options.TotalTimeout,
            ExitTimeout = _options.ExitTimeout,
            CancelGracePeriod = _options.CancelGracePeriod,
        };
        return client.Run(options, cancellation);
    }

    private static string NewCorrelationId() => Guid.NewGuid().ToString("D");

    /// <summary>Maps one raw edge-tts voice entry onto the normalized record. Gender and accent
    /// come from the metadata fields only: names, descriptions, and group names are never mined.</summary>
    private static VoiceCatalogRecord NormalizeVoice(JsonElement voice, string sourceRevision)
    {
        string voiceId = RequiredString(voice, "ShortName");
        string displayName = OptionalString(voice, "Name") ?? voiceId;
        // The raw catalog has no separate description field; FriendlyName is display metadata.
        string? description = null;
        VoiceGender gender = OptionalString(voice, "Gender")?.ToLowerInvariant() switch
        {
            "female" => VoiceGender.Female,
            "male" => VoiceGender.Male,
            _ => VoiceGender.Unknown,
        };
        VoiceAccent accent = OptionalString(voice, "Locale") switch
        {
            "en-US" => VoiceAccent.Us,
            "en-GB" => VoiceAccent.Uk,
            _ => VoiceAccent.Unknown,
        };
        string? status = OptionalString(voice, "Status");
        bool available = status is null or "GA";
        string? problemReason = available ? null : $"service status: {status ?? "unknown"}";
        return new VoiceCatalogRecord(
            new VoiceReference(ProviderId, voiceId),
            BuiltIn: true,
            displayName,
            description,
            gender,
            accent,
            sourceRevision,
            available,
            problemReason);
    }

    private static string RequiredString(JsonElement element, string property) =>
        OptionalString(element, property)
        ?? throw new EdgeFailedException(
            $"Edge catalog voice entry lacks the required '{property}' field.",
            EdgeFailureKind.MalformedResponse);

    private static string? OptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The chunk limit counts Unicode scalar values, matching the worker's Python
    /// <c>len()</c>; UTF-16 length would reject valid astral-character text.</summary>
    private static int ScalarCount(string text)
    {
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
            count++;
        return count;
    }

    private static string DescribeSettings(EdgeSynthesisSettings settings)
    {
        var parts = new List<string>();
        if (settings.Rate is not null)
            parts.Add($"Rate={settings.Rate}");
        if (settings.Volume is not null)
            parts.Add($"Volume={settings.Volume}");
        if (settings.Pitch is not null)
            parts.Add($"Pitch={settings.Pitch}");
        return string.Join(", ", parts);
    }

    private static string TailOrEmpty(EdgeWorkerOutcome outcome) =>
        outcome.StdErrTail.Count == 0 ? "Worker stderr was empty." :
        "Worker stderr tail: " + string.Join(" | ", outcome.StdErrTail.TakeLast(5));
}
