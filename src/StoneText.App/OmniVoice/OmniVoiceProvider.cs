using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Text;
using StoneText.App.WorkerClient;

namespace StoneText.App.OmniVoice;

/// <summary>
/// The local OmniVoice text-to-speech provider: a CUDA-only zero-shot model serving chunks from
/// resident worker processes. The provider is available when its staged interpreter, worker,
/// catalog, and model snapshot are on disk and one bounded question finds a usable CUDA device;
/// there is no compute capability floor, because the runtime selects its kernels at load time.
/// Each resident worker keeps the model loaded between chunks and serves one protocol
/// conversation, and the provider runs the configured number of them at once, so a request takes
/// an idle worker instead of queueing behind another conversation. Its designed voices may serve
/// as a fallback voice because it runs locally, and every check that needs no worker comes first,
/// so a rejection never depends on the worker's wording.
/// </summary>
internal sealed class OmniVoiceProvider : ITtsProvider, ICustomVoicePool, IDisposable
{
    public const string ProviderId = "omnivoice";

    /// <summary>The provider's own reported chunk limit: 600 Unicode characters per chunk, well
    /// below the worker's 30-second internal re-chunk threshold so StoneText keeps seam control.</summary>
    public const int ChunkLimitCharacters = 600;

    /// <summary>24 kHz mono 16-bit PCM, the only format the worker writes.</summary>
    public static readonly TtsAudioFormat NativeFormat = new("wav", 24000, 1, bitsPerSample: 16);

    /// <summary>The one device this provider runs on; it has no CPU mode to fall back to.</summary>
    public const string Device = "cuda";

    private static readonly string[] SpeedControls = ["rate", "speed"];

    private static readonly TtsProviderPolicy DeclaredPolicy = new(
        FailureMayBeRetried: true, MayServeAsFallback: true, RequiresFallbackVoices: false);

    private readonly OmniVoiceProviderOptions _options;
    private readonly Lazy<ComputeCapabilityProbeResult> _capability;
    private readonly ResidentWorkerPool _pool;
    private readonly Voice.CustomVoicePool? _customPool;
    private readonly ConcurrentDictionary<string, string> _lastReferenceClip = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _anchorLocks = new(StringComparer.OrdinalIgnoreCase);

    public OmniVoiceProvider(OmniVoiceProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.CapabilityProbe);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.WorkerCount, 1);
        _options = options;
        _customPool = string.IsNullOrWhiteSpace(options.CustomVoiceAreaRoot)
            ? null
            : new Voice.CustomVoicePool(options.CustomVoiceAreaRoot);
        _pool = new ResidentWorkerPool(
            options.WorkerCount,
            options.IdleTimeout,
            options.WorkerLifetime,
            "The OmniVoice provider was disposed.",
            NewWorker);
        // At most one question per provider, and only after every staged asset is present.
        _capability = new Lazy<ComputeCapabilityProbeResult>(
            () => options.CapabilityProbe.Probe(NvidiaSmiComputeCapabilityProbe.ProbeDeadline),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Static provider description. The provider declares that its failures may be retried, that
    /// its voices may not serve as a fallback voice, and that a cast using it requires no fallback
    /// voices. Availability is the staged asset check plus the one CUDA device question.
    /// </summary>
    public TtsProviderDescription Describe()
    {
        string? reason = UnavailableReason();
        return new TtsProviderDescription(
            ProviderId,
            OnlineRequired: false,
            ChunkLimitCharacters,
            NativeFormat,
            Device: Device,
            RuntimeRevision: _options.RuntimeRevision,
            UsableConcurrency: _options.WorkerCount,
            SupportedControls: SpeedControls,
            Available: reason is null,
            AvailabilityReason: reason,
            Policy: DeclaredPolicy);
    }

    /// <summary>
    /// The pinned catalog read from disk on every call, plus the custom voice area rows when one
    /// is wired. A catalog the provider cannot use is a named provider-unavailable failure, and
    /// a provider that cannot run here contributes no voices at all.
    /// </summary>
    public TtsCatalogResult Catalog(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (UnavailableReason() is { } reason)
            throw new TtsFailedException(reason, TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        TtsCatalogResult shipped = OmniVoiceCatalog.Read(_options.CatalogFile);
        if (string.IsNullOrWhiteSpace(_options.CustomVoiceAreaRoot))
            return shipped;
        Voice.CustomVoiceAreaResult area = Voice.CustomVoiceCatalog.Read(_options.CustomVoiceAreaRoot, ProviderId);
        if (area.Records.Count == 0)
            return shipped;
        return new TtsCatalogResult(
            [.. shipped.Records, .. area.Records],
            shipped.SourceRevision + "+" + area.Revision,
            shipped.RetrievedAt);
    }

    /// <summary>
    /// Synthesizes one text chunk through a resident worker, waiting while every configured worker
    /// is busy. A foreign voice, an unsupported or out-of-range speed, blank or oversized text, an
    /// unavailable runtime, and a voice the catalog does not hold are rejected before a worker
    /// starts. The
    /// reported duration is measured from the file the worker wrote, so the provider never reports
    /// a number it did not measure.
    /// </summary>
    public TtsSynthesisResult Synthesize(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        if (request.Voice.Provider != ProviderId)
        {
            throw new TtsFailedException(
                $"OmniVoice synthesis needs an {ProviderId} voice reference, got provider '{request.Voice.Provider}'.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (settings.Volume is not null || settings.Pitch is not null || !settings.TryEffectiveSpeed(out double? speedFactor))
        {
            throw new TtsFailedException(
                $"OmniVoice synthesis supports a speed factor in {TtsSynthesisSettings.MinSpeed}..{TtsSynthesisSettings.MaxSpeed} only; volume and pitch have no control.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        double? speed = speedFactor is { } factor && factor != 1.0 ? factor : null;
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new TtsFailedException(
                "OmniVoice synthesis needs a nonempty text chunk.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        int scalars = UnicodeText.ScalarCount(request.Text);
        if (scalars > ChunkLimitCharacters)
        {
            throw new TtsFailedException(
                $"OmniVoice text chunk is {scalars} Unicode characters; the chunk limit is {ChunkLimitCharacters}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (UnavailableReason() is { } reason)
            throw new TtsFailedException(reason, TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);

        cancellation.ThrowIfCancellationRequested();
        OmniVoiceDesignRow? row = OmniVoiceCatalog.ReadRows(_options.CatalogFile)
            .FirstOrDefault(candidate => string.Equals(
                candidate.VoiceId, request.Voice.VoiceId, StringComparison.Ordinal));
        string correlationId = Guid.NewGuid().ToString("D");
        string destination = request.DestinationPath;
        int? seed = ComputeSeed(request.TextHash, request.AttemptIndex);
        string language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language;
        string? anchorPath = null;
        string requestLine;
        if (row is not null)
        {
            anchorPath = AnchorPath(request.AnchorDirectory, row.VoiceId);
            requestLine = OmniVoiceProtocol.SynthesizeRequest(
                correlationId, row.VoiceId, request.Text, row.Design, destination, anchorPath, seed, language, speed);
        }
        else
        {
            if (_customPool is null
                || !_customPool.TrySelectForSynthesis(
                    request.Voice, request.AttemptIndex, out Voice.CustomVoiceReferenceClip? clip)
                || clip is null)
            {
                throw new TtsFailedException(
                    $"The OmniVoice voice pool for '{request.Voice.VoiceId}' is unavailable: it has no readable reference clip.",
                    TtsFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable);
            }
            requestLine = OmniVoiceProtocol.CustomSynthesizeRequest(
                correlationId,
                request.Voice.VoiceId,
                request.Text,
                clip.AudioPath,
                clip.Transcript,
                destination,
                seed,
                language,
                speed);
        }

        SemaphoreSlim? anchorLock = null;
        bool anchorLockHeld = false;
        ResidentWorker? worker = null;
        bool slotHeld = false;
        try
        {
            // The anchor lock is taken before the worker slot so a request waiting to create an
            // anchor never holds a worker slot another request needs to finish that creation.
            if (anchorPath is not null && !File.Exists(anchorPath))
            {
                anchorLock = _anchorLocks.GetOrAdd(anchorPath, static _ => new SemaphoreSlim(1, 1));
                anchorLock.Wait(cancellation);
                anchorLockHeld = true;
                if (File.Exists(anchorPath))
                {
                    anchorLock.Release();
                    anchorLockHeld = false;
                }
            }
            _pool.WaitForRequestSlot(cancellation);
            slotHeld = true;
            worker = _pool.Rent();
            WorkerClientDone done;
            try
            {
                done = worker.Client.Send(
                    requestLine,
                    correlationId,
                    destination,
                    cancellation,
                    OmniVoiceProtocol.CancelRequest(correlationId),
                    _options.CancelGracePeriod);
            }
            catch (WorkerClientStopException stop)
            {
                throw Translate(stop, correlationId, destination, cancellation);
            }
            OmniVoiceProtocol.ParseDone(done.DoneLine);
            return Complete(request, destination);
        }
        finally
        {
            if (slotHeld)
                _pool.EndRequest(worker);
            if (anchorLockHeld)
                anchorLock!.Release();
        }
    }

    /// <summary>
    /// True when the custom voice area holds a folder for the voice id, even when the pool inside is unreadable.
    /// </summary>
    public bool IsCustomVoice(VoiceReference voice)
    {
        if (string.IsNullOrWhiteSpace(_options.CustomVoiceAreaRoot))
            return false;
        try
        {
            return Directory.Exists(Path.Combine(_options.CustomVoiceAreaRoot, voice.VoiceId));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Draws one uniform-random reference clip from the voice's own pool. The pool folder is the
    /// voice id under the area root, read from disk on every draw so a save lands immediately.
    /// The clip drawn by the previous request for the same voice is excluded, so a regeneration
    /// after a pop (or a retried chunk) hears a different zero-shot reference; a pool with only
    /// one usable clip returns it again. The exclusion is the immediately previous draw, so with
    /// several concurrent workers another chunk's draw may stand between the two attempts.
    /// </summary>
    public bool TryDrawReferenceClip(VoiceReference voice, out string audioPath, out string transcript)
    {
        audioPath = "";
        transcript = "";
        if (!string.Equals(voice.Provider, ProviderId, StringComparison.Ordinal))
            return false;
        if (_customPool is null)
            return false;
        _lastReferenceClip.TryGetValue(voice.VoiceId, out string? previous);
        if (!_customPool.TryDraw(voice, out Voice.CustomVoiceReferenceClip? clip, previous)
            || clip is null)
            return false;
        audioPath = clip.AudioPath;
        transcript = clip.Transcript;
        _lastReferenceClip[voice.VoiceId] = clip.AudioPath;
        return true;
    }

    /// <summary>
    /// The deterministic non-negative 31-bit seed of one synthesis attempt, derived from the
    /// chunk's text hash and the attempt index so attempt 0 is reproducible and a retry explores a
    /// new sample. Null when the request carries no text hash.
    /// </summary>
    internal static int? ComputeSeed(string? textHash, int attemptIndex)
    {
        if (string.IsNullOrWhiteSpace(textHash))
            return null;
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{textHash}:{attemptIndex}"));
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(digest) & 0x7FFF_FFFF);
    }

    private static string? AnchorPath(string? anchorDirectory, string voiceId)
    {
        if (string.IsNullOrWhiteSpace(anchorDirectory)
            || string.IsNullOrWhiteSpace(voiceId)
            || !string.Equals(Path.GetFileName(voiceId), voiceId, StringComparison.Ordinal)
            || voiceId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || voiceId.Contains(':'))
            return null;
        return Path.Combine(Path.GetFullPath(anchorDirectory), voiceId + ".pt");
    }

    /// <summary>
    /// Disposes idle resident workers so the next request starts a fresh one, and retires every
    /// rented worker so it is disposed when its in-flight request returns. The provider stays usable.
    /// </summary>
    public void ReleaseWorkers() => _pool.ReleaseWorkers();

    public void Dispose() => _pool.Dispose();

    /// <summary>
    /// The result for a completed round: the duration is read from the file the worker wrote. A
    /// file the declared WAV format does not describe is a local output failure rather than a
    /// synthesis one, because nothing about the text or the voice is left to retry. A well-formed
    /// file that holds no samples is different: the provider produced no audio, so a retry can
    /// produce a different result, and the run's retry and fallback rules may handle it.
    /// </summary>
    internal static TtsSynthesisResult Complete(TtsSynthesisRequest request, string audioPath)
    {
        ArgumentNullException.ThrowIfNull(request);
        NativeAudioInfo measured;
        try
        {
            measured = NativeWavAudio.Measure(audioPath, NativeFormat);
        }
        catch (InvalidNativeAudioException ex)
        {
            throw ex is EmptyNativeAudioException
                ? new TtsFailedException(
                    $"The OmniVoice worker produced no audio: {ex.Message}",
                    TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis)
                : new TtsFailedException(
                    $"The OmniVoice worker wrote a file the declared WAV format does not describe: {ex.Message}",
                    TtsFailureKind.WorkerReported, TtsFailureCategory.LocalOutput);
        }
        return new TtsSynthesisResult(request.Voice, audioPath, NativeFormat, measured.DurationSeconds);
    }

    /// <summary>
    /// The first reason the runtime cannot synthesize here, in the order a chunk needs it, or null
    /// when it can. A missing asset names its path, because a staged bundle the user moved is the
    /// likeliest cause. A missing model revision names that no snapshot is staged, and the CUDA
    /// question answers only after every file is present.
    /// </summary>
    private string? UnavailableReason()
    {
        if (!File.Exists(_options.PythonExecutable))
            return $"The OmniVoice worker interpreter is missing: {_options.PythonExecutable}.";
        if (!File.Exists(_options.WorkerScript))
            return $"The OmniVoice worker script is missing: {_options.WorkerScript}.";
        if (!File.Exists(_options.CatalogFile))
            return $"The OmniVoice voice catalog is missing: {_options.CatalogFile}.";
        if (string.IsNullOrWhiteSpace(_options.ModelRevision))
        {
            return "The OmniVoice model revision is unpublished, so no model snapshot is staged; "
                + "the worker bundle manifest carries no model revision.";
        }
        string snapshot = _options.SnapshotDirectory;
        string config = Path.Combine(snapshot, "config.json");
        if (!File.Exists(config))
            return $"The OmniVoice model snapshot is missing config.json: {config}.";
        string weights = Path.Combine(snapshot, "model.safetensors");
        if (!File.Exists(weights))
            return $"The OmniVoice model snapshot is missing model.safetensors: {weights}.";
        return DeviceUnavailable(_capability.Value);
    }

    /// <summary>
    /// The reason no usable CUDA device was found, or null when the probe reported one. There is
    /// no capability floor for this provider: any card the probe can name has the kernels the
    /// runtime compiles for it. Every other outcome is unavailable, and the probe's own evidence
    /// stays quoted so a failed or malformed answer is diagnosable.
    /// </summary>
    private static string? DeviceUnavailable(ComputeCapabilityProbeResult capability)
    {
        const string prefix = "The OmniVoice provider needs a usable CUDA device; no usable CUDA device was found";
        return capability.Status switch
        {
            ComputeCapabilityProbeStatus.Reported => null,
            ComputeCapabilityProbeStatus.Missing =>
                $"{prefix}: nvidia-smi was not found.",
            ComputeCapabilityProbeStatus.Failed =>
                $"{prefix}: nvidia-smi failed to report this machine's CUDA capability: {capability.Evidence}.",
            ComputeCapabilityProbeStatus.TimedOut =>
                $"{prefix}: nvidia-smi did not answer within "
                + $"{NvidiaSmiComputeCapabilityProbe.ProbeDeadline.TotalSeconds:0} seconds.",
            ComputeCapabilityProbeStatus.NoValue =>
                $"{prefix}: nvidia-smi reported no CUDA capability for this machine.",
            ComputeCapabilityProbeStatus.Malformed =>
                $"{prefix}: nvidia-smi reported an unreadable CUDA capability: '{capability.Evidence}'.",
            _ => $"{prefix}: this machine's CUDA capability could not be determined.",
        };
    }

    /// <summary>
    /// One resident worker: a kill-on-close job its child joins at low priority, and the protocol
    /// conversation over that job. The client starts the child lazily on the first send and
    /// replaces it after a process-level protocol fault, so a retry after a worker error reuses
    /// the same conversation.
    /// </summary>
    private ResidentWorker NewWorker(long generation)
    {
        var job = JobObject.CreateKillOnClose();
        var client = new ResidentWorkerClient(
            new ProcessWorkerTransport(job, ChildLaunchAttributes.Low),
            new OmniVoiceLaunch
            {
                PythonExecutable = _options.PythonExecutable,
                WorkerScript = _options.WorkerScript,
                WorkingDirectory = _options.WorkingDirectory,
                ChildEnvironment = ChildEnvironment(),
            },
            OmniVoiceProtocol.Version,
            _options.HandshakeTimeout,
            _options.TotalTimeout);
        return new ResidentWorker(job, client, generation);
    }

    /// <summary>
    /// The child environment: the caller's values plus the three pinned Hugging Face facts that
    /// keep the worker offline and reading the staged model home, and the manifest-pinned model
    /// revision when one is published. Nothing else is overridden.
    /// </summary>
    private Dictionary<string, string> ChildEnvironment()
    {
        const string revisionVariable = "STONETEXT_OMNIVOICE_REVISION";
        var environment = new Dictionary<string, string>(_options.ChildEnvironment, StringComparer.Ordinal)
        {
            ["HF_HOME"] = _options.ModelHome,
            ["HF_HUB_OFFLINE"] = "1",
            ["TRANSFORMERS_OFFLINE"] = "1",
        };
        if (string.IsNullOrWhiteSpace(_options.ModelRevision))
            environment.Remove(revisionVariable);
        else
            environment[revisionVariable] = _options.ModelRevision;
        return environment;
    }

    /// <summary>
    /// Renders the resident client's neutral stops as OmniVoice failures: the same kinds and TTS
    /// failure categories the other providers use, with this provider's wording. A worker or
    /// client cancellation is the caller's outcome, not a TTS failure; the next attempt gets a
    /// fresh worker in the same job.
    /// </summary>
    private static Exception Translate(
        WorkerClientStopException stop, string correlationId, string? committedResultFile, CancellationToken cancellation)
    {
        // The client discards a raced commit on its own cancel path; a worker that cancels itself
        // mid-run keeps the same no-committed-state promise here.
        if (stop.Reason == WorkerStopReason.WorkerCancelledEvent)
            WorkerClientLaunch.DiscardCommittedResult(committedResultFile);

        return stop.Reason switch
        {
            WorkerStopReason.SpawnFailed =>
                new TtsFailedException(
                    $"Could not start the OmniVoice worker: {stop.Detail}", TtsFailureKind.SpawnFailed),
            WorkerStopReason.JobAssignmentFailed =>
                new TtsFailedException(
                    $"Could not assign the OmniVoice worker to its job: {stop.Detail}",
                    TtsFailureKind.JobAssignmentFailed),
            WorkerStopReason.HandshakeTimeout or WorkerStopReason.HandshakeStdoutClosed =>
                new TtsFailedException(
                    $"OmniVoice worker handshake failed: {stop.Detail}. {stop.StdErrTail}",
                    TtsFailureKind.PrematureEof),
            WorkerStopReason.HandshakeErrorEvent or WorkerStopReason.WorkerErrorEvent =>
                WorkerReported(stop),
            WorkerStopReason.HandshakeUnexpectedEvent =>
                new TtsFailedException(
                    $"OmniVoice worker handshake failed: {stop.Detail}. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.MalformedLine =>
                new TtsFailedException(
                    $"Malformed OmniVoice worker response: '{stop.Detail}'. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.ProtocolMismatch =>
                new TtsFailedException(
                    $"OmniVoice worker protocol version mismatch: worker speaks {stop.SpokenProtocol}, "
                    + $"application expects {OmniVoiceProtocol.Version}. {stop.StdErrTail}",
                    TtsFailureKind.VersionMismatch),
            WorkerStopReason.CorrelationMismatch =>
                new TtsFailedException(
                    $"OmniVoice worker correlation mismatch: done carried id "
                    + $"'{stop.DoneCorrelationId ?? "(none)"}' for request '{correlationId}'. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.SecondHandshake =>
                new TtsFailedException(
                    $"OmniVoice worker sent a second handshake. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.UnknownEvent =>
                new TtsFailedException(
                    $"OmniVoice worker sent an unknown event: '{stop.Detail}'. {stop.StdErrTail}",
                    TtsFailureKind.MalformedResponse),
            WorkerStopReason.StdoutClosedBeforeDone =>
                new TtsFailedException(
                    "OmniVoice worker closed stdout before completing"
                    + (stop.WorkerHadExited && stop.ShowExitCode ? $" (exit code {stop.ExitCode})" : "")
                    + $". {stop.StdErrTail}",
                    TtsFailureKind.PrematureEof),
            WorkerStopReason.TotalTimeoutExceeded =>
                new TtsFailedException(
                    $"OmniVoice operation exceeded its time budget of {stop.TimeBudget}. {stop.StdErrTail}",
                    TtsFailureKind.WorkerExited),
            WorkerStopReason.WorkerCancelledEvent or WorkerStopReason.ClientCancel =>
                Cancelled(stop.StdErrTail, cancellation),
            WorkerStopReason.NoExitAfterDone =>
                new TtsFailedException(
                    $"OmniVoice worker did not exit after reporting completion. {stop.StdErrTail}",
                    TtsFailureKind.WorkerExited),
            WorkerStopReason.ExitCodeAfterDone =>
                new TtsFailedException(
                    $"OmniVoice worker exited with code {stop.ExitCode} after reporting completion. "
                    + stop.StdErrTail,
                    TtsFailureKind.WorkerExited),
            WorkerStopReason.MissingResultFile =>
                new TtsFailedException(
                    $"OmniVoice worker reported completion but wrote no output file: {stop.Detail}. "
                    + stop.StdErrTail,
                    TtsFailureKind.WorkerReported),
            _ => throw new ArgumentOutOfRangeException(nameof(stop), stop.Reason, "unknown worker stop reason"),
        };
    }

    /// <summary>
    /// Renders a worker error event as the typed TTS failure it is: the category chooses the
    /// prefix and the failure category, the worker's native reason stays the message body, and an
    /// unknown category stays unnamed. The worker keeps serving after this event, so the next
    /// chunk (a retry included) uses the same process.
    /// </summary>
    private static TtsFailedException WorkerReported(WorkerClientStopException stop)
    {
        string? category = stop.RawEventLine is null ? null : OmniVoiceProtocol.Parse(stop.RawEventLine)?.Category;
        return category switch
        {
            OmniVoiceProtocol.CategoryProviderUnavailable => new TtsFailedException(
                $"OmniVoice provider unavailable: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable),
            OmniVoiceProtocol.CategoryVoiceUnusable => new TtsFailedException(
                $"OmniVoice voice unusable: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable),
            OmniVoiceProtocol.CategoryInvalidRequest => new TtsFailedException(
                $"OmniVoice request invalid: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest),
            OmniVoiceProtocol.CategorySynthesis => new TtsFailedException(
                $"OmniVoice synthesis failed: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis),
            OmniVoiceProtocol.CategoryLocalOutput => new TtsFailedException(
                $"OmniVoice local output failed: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.LocalOutput),
            _ => new TtsFailedException(
                $"OmniVoice worker reported an unnamed failure: {stop.Detail}. {stop.StdErrTail}",
                TtsFailureKind.WorkerReported),
        };
    }

    private static OperationCanceledException Cancelled(string stderrTail, CancellationToken cancellation) =>
        new($"OmniVoice synthesis was cancelled; no output was committed. {stderrTail}", cancellation);

    /// <summary>The launch facts the resident session shares with every worker client.</summary>
    private sealed record OmniVoiceLaunch : WorkerLaunchOptions;
}
