using System.Globalization;
using System.Text.Json;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Text;
using StoneText.App.WorkerClient;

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
    /// reports it as its usable concurrency, with no cap of its own.</summary>
    public int ConfiguredConcurrency { get; init; }

    /// <summary>The worker bundle identity the application folder opened; a folder that stages
    /// no worker manifest reports "unpublished" and the description carries that sentinel.</summary>
    public string RuntimeRevision { get; init; } = "unpublished";

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long an idle resident worker waits for its next request before the provider retires
    /// it. A later request starts a fresh worker process in its own kill-on-close job.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a resident worker may serve after creation. The provider retires an expired
    /// worker at the end of its request or from the idle timer, so the next request starts fresh.
    /// </summary>
    public TimeSpan WorkerLifetime { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// The application-facing Edge TTS provider: Describe, Catalog, and Synthesize over a bounded
/// pool of resident Edge worker processes. Voice identity is provider-qualified; settings
/// beyond the supported speed factor are rejected, never translated; every failure is a typed
/// category that preserves the provider id and the native reason; cancellation is its own outcome.
/// </summary>
public sealed class EdgeProvider : ITtsProvider, IDisposable
{
    public const string ProviderId = "edge";

    /// <summary>The application chunk-limit policy: 2,000 Unicode characters per chunk. This is
    /// StoneText policy, not a service byte guarantee; the service may split further.</summary>
    public const int ChunkLimitCharacters = 2000;

    /// <summary>The one native format Edge writes: MP3 at 24 kHz mono with the 96 kbps target.</summary>
    public static readonly TtsAudioFormat NativeFormat = new(
        "mp3", sampleRateHz: 24000, channels: 1, targetBitrateBps: 96000);

    private readonly EdgeProviderOptions _options;
    private readonly ResidentWorkerPool _pool;

    public EdgeProvider(EdgeProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _pool = new ResidentWorkerPool(
            options.ConfiguredConcurrency,
            options.IdleTimeout,
            options.WorkerLifetime,
            "The Edge provider was disposed.",
            NewWorker);
    }

    /// <summary>
    /// Static provider description. Availability reflects the local worker assets only: Edge is
    /// online-required, and no local check can certify the online service. The provider itself
    /// declares that its failures may be retried, that its voices may not serve as a fallback
    /// voice, and that a cast using it requires fallback voices.
    /// </summary>
    public TtsProviderDescription Describe()
    {
        bool pythonPresent = File.Exists(_options.PythonExecutable);
        bool scriptPresent = File.Exists(_options.WorkerScript);
        string? reason = (pythonPresent, scriptPresent) switch
        {
            (true, true) => null,
            (false, _) => $"the Edge worker interpreter is missing: {_options.PythonExecutable}",
            (_, false) => $"the Edge worker script is missing: {_options.WorkerScript}",
        };
        return new TtsProviderDescription(
            ProviderId,
            OnlineRequired: true,
            ChunkLimitCharacters,
            NativeFormat,
            Device: null,
            RuntimeRevision: _options.RuntimeRevision,
            UsableConcurrency: _options.ConfiguredConcurrency,
            SupportedControls: ["rate", "speed"],
            Available: reason is null,
            AvailabilityReason: reason,
            Policy: new TtsProviderPolicy(
                FailureMayBeRetried: true, MayServeAsFallback: false, RequiresFallbackVoices: true));
    }

    /// <summary>
    /// Lists the live service catalog as normalized records. Refresh is the same operation; on
    /// an outage it fails visibly with a typed category, and the caller keeps its last success.
    /// </summary>
    public TtsCatalogResult Catalog(CancellationToken cancellation)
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
            throw new TtsFailedException(
                $"Edge worker reported catalog completion without a voice list. {TailOrEmpty(outcome)}",
                TtsFailureKind.MalformedResponse);
        }
        string sourceRevision = done.SourceRevision ?? "";
        var records = new List<VoiceCatalogRecord>();
        foreach (JsonElement voice in done.Voices.Value.EnumerateArray())
            records.Add(NormalizeVoice(voice, sourceRevision));
        return new TtsCatalogResult(records, sourceRevision, DateTimeOffset.Now);
    }

    /// <summary>
    /// Synthesizes one text chunk into the caller-owned destination path. A speed factor in
    /// 0.85..1.25 becomes the worker's percent rate; volume, pitch, and an out-of-range speed
    /// are rejected as invalid requests before any worker starts, as are foreign voice
    /// references and out-of-limit text. The result declares the actual voice and the native
    /// output format.
    /// </summary>
    public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        if (request.Voice.Provider != ProviderId)
        {
            throw new TtsFailedException(
                $"Edge synthesis needs an edge voice reference, got provider '{request.Voice.Provider}'.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (settings.Volume is not null || settings.Pitch is not null || !settings.TryEffectiveSpeed(out double? speedFactor))
        {
            throw new TtsFailedException(
                $"Edge synthesis supports a speed factor in {TtsSynthesisSettings.MinSpeed}..{TtsSynthesisSettings.MaxSpeed} only; unsupported settings: {DescribeSettings(settings)}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new TtsFailedException(
                "Edge synthesis needs a nonempty text chunk.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (UnicodeText.ScalarCount(request.Text) > ChunkLimitCharacters)
        {
            throw new TtsFailedException(
                $"Edge text chunk is {UnicodeText.ScalarCount(request.Text)} Unicode characters; the chunk limit is {ChunkLimitCharacters}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }

        string correlationId = NewCorrelationId();
        string? rate = speedFactor is { } factor && factor != 1.0 ? FormatRate(factor) : null;
        EdgeWorkerOutcome outcome = RunWorker(
            requestLine: EdgeProtocol.SynthesizeRequest(correlationId, request.Voice.VoiceId, request.Text, request.DestinationPath, rate),
            correlationId,
            committedResultFile: request.DestinationPath,
            cancellation);

        double duration = outcome.DoneEvent.DurationSeconds ?? 0;
        if (duration <= 0)
        {
            throw new TtsFailedException(
                $"Edge worker reported completion without a positive measured duration. {TailOrEmpty(outcome)}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
        }
        return new TtsSynthesisResult(
            request.Voice,
            request.DestinationPath,
            NativeFormat,
            duration);
    }

    private EdgeWorkerOutcome RunWorker(string requestLine, string correlationId, string? committedResultFile, CancellationToken cancellation)
    {
        _pool.WaitForRequestSlot(cancellation);
        ResidentWorker? worker = null;
        try
        {
            worker = _pool.Rent();
            WorkerClientDone done;
            try
            {
                // Edge preserves its own result-file contract (a completed round needs an existing
                // file, including the empty native frame-count case), so the resident client does
                // not apply its non-empty OmniVoice check here.
                done = worker.Client.Send(
                    requestLine,
                    correlationId,
                    null,
                    cancellation,
                    EdgeProtocol.CancelRequest(correlationId),
                    _options.CancelGracePeriod);
            }
            catch (WorkerClientStopException stop)
            {
                if (stop.Reason is WorkerStopReason.ClientCancel or WorkerStopReason.WorkerCancelledEvent)
                    WorkerClientLaunch.DiscardCommittedResult(committedResultFile);
                throw EdgeWorkerClient.Translate(stop, correlationId, committedResultFile, cancellation);
            }
            var outcome = new EdgeWorkerOutcome(
                done.CorrelationId,
                EdgeProtocol.Parse(done.DoneLine)!,
                done.StdErrTail);
            if (committedResultFile is not null && !File.Exists(committedResultFile))
            {
                var stop = new WorkerClientStopException(
                    WorkerStopReason.MissingResultFile,
                    committedResultFile,
                    TailOrEmpty(outcome));
                throw EdgeWorkerClient.Translate(stop, correlationId, committedResultFile, cancellation);
            }
            return outcome;
        }
        finally
        {
            _pool.EndRequest(worker);
        }
    }

    /// <summary>
    /// Disposes idle resident workers so the next request starts a fresh one, and retires every
    /// rented worker so it is disposed when its in-flight request returns. The provider stays usable.
    /// </summary>
    public void ReleaseWorkers() => _pool.ReleaseWorkers();

    public void Dispose() => _pool.Dispose();

    /// <summary>One resident worker: a kill-on-close job its child joins at low priority, and the
    /// protocol conversation over that job. The client starts the child lazily on the first send.</summary>
    private ResidentWorker NewWorker(long generation)
    {
        var job = JobObject.CreateKillOnClose();
        var client = new ResidentWorkerClient(
            new ProcessWorkerTransport(job, ChildLaunchAttributes.Low),
            new EdgeLaunch
            {
                PythonExecutable = _options.PythonExecutable,
                WorkerScript = _options.WorkerScript,
                WorkerArguments = _options.WorkerArguments,
                WorkingDirectory = _options.WorkingDirectory,
                ChildEnvironment = _options.ChildEnvironment,
            },
            EdgeProtocol.Version,
            _options.HandshakeTimeout,
            _options.TotalTimeout);
        return new ResidentWorker(job, client, generation);
    }

    private static string NewCorrelationId() => Guid.NewGuid().ToString("D");

    /// <summary>Maps one raw edge-tts voice entry onto the normalized record. Gender, accent, and
    /// the multilingual mark come from the metadata fields only: names, descriptions, and group
    /// names are never mined.</summary>
    private static VoiceCatalogRecord NormalizeVoice(JsonElement voice, string sourceRevision)
    {
        string voiceId = RequiredString(voice, "ShortName");
        string displayName = FriendlyName(voiceId, OptionalString(voice, "Name"));
        // The raw catalog has no separate description field; FriendlyName is display metadata.
        string? description = null;
        bool multilingual = voiceId.Contains("MultilingualNeural", StringComparison.OrdinalIgnoreCase);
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
            problemReason,
            Multilingual: multilingual,
            Age: AgeOf(voiceId));
    }

    /// <summary>
    /// The short name a reader compares across columns: the persona alone, for example "Ava",
    /// never the service's full "Microsoft Server Speech Text to Speech Voice (en-US, AvaNeural)"
    /// name. The live service's Name field carries the persona after a comma; the fixture and any
    /// entry without that shape falls back to the ShortName's final segment. A multilingual
    /// persona keeps the service marker, so "Ava (Multilingual)" never collides with the plain
    /// "Ava" as a second identical row. The identity stays the ShortName, so no reader of this
    /// value can mistake it for one.
    /// </summary>
    private static string FriendlyName(string voiceId, string? serviceName)
    {
        int comma = serviceName?.LastIndexOf(',') ?? -1;
        string persona = comma >= 0
            ? serviceName![(comma + 1)..].Trim().TrimEnd(')')
            : voiceId[(voiceId.LastIndexOf('-') + 1)..];
        const string MarkedSuffix = "MultilingualNeural";
        if (persona.EndsWith(MarkedSuffix, StringComparison.Ordinal))
        {
            string plain = persona[..^MarkedSuffix.Length];
            return plain.Length > 0 ? plain + " (Multilingual)" : voiceId;
        }
        if (persona.EndsWith("Neural", StringComparison.Ordinal))
            persona = persona[..^"Neural".Length];
        return persona.Length > 0 ? persona : voiceId;
    }

    private static string RequiredString(JsonElement element, string property) =>
        OptionalString(element, property)
        ?? throw new TtsFailedException(
            $"Edge catalog voice entry lacks the required '{property}' field.",
            TtsFailureKind.MalformedResponse);

    private static string? OptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The percent rate the worker takes for one speed factor: 1.10 becomes "+10%",
    /// 0.90 becomes "-10%".</summary>
    private static string FormatRate(double factor)
    {
        double percent = (factor - 1.0) * 100.0;
        string sign = percent >= 0 ? "+" : "-";
        return sign + Math.Abs(percent).ToString("0.##", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// The coarse age bucket a built-in Edge voice catalogs under: the known child personas
    /// catalog as child, and every other voice stays unknown rather than guessed from its name.
    /// </summary>
    internal static VoiceAge AgeOf(string voiceId) =>
        voiceId.Contains("AnaNeural", StringComparison.OrdinalIgnoreCase)
        || voiceId.Contains("MaisieNeural", StringComparison.OrdinalIgnoreCase)
            ? VoiceAge.Child
            : VoiceAge.Unknown;

    private static string DescribeSettings(TtsSynthesisSettings settings)
    {
        var parts = new List<string>();
        if (settings.Rate is not null)
            parts.Add($"Rate={settings.Rate}");
        if (settings.Speed is not null)
            parts.Add($"Speed={settings.Speed.Value.ToString(CultureInfo.InvariantCulture)}");
        if (settings.Volume is not null)
            parts.Add($"Volume={settings.Volume}");
        if (settings.Pitch is not null)
            parts.Add($"Pitch={settings.Pitch}");
        return string.Join(", ", parts);
    }

    private static string TailOrEmpty(EdgeWorkerOutcome outcome) =>
        outcome.StdErrTail.Count == 0 ? "Worker stderr was empty." :
        "Worker stderr tail: " + string.Join(" | ", outcome.StdErrTail.TakeLast(5));

    private sealed record EdgeLaunch : WorkerLaunchOptions;
}
