using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Text;

namespace StoneText.App.Phonon;

/// <summary>
/// The local Phonon text-to-speech provider: ptts.exe off the network, one child per chunk, each
/// pinned to a planned core. The runtime is a fixed bundle, so the provider is available when its
/// pieces are on disk and, for the CUDA device mode, when this machine's compute capability covers
/// the pinned kernels. The catalogue can never go stale, and the only capacity question is how many
/// planned cores may run a chunk at once. Everything the provider can check without spawning a
/// child it checks first, so a rejection never depends on ptts's wording.
/// </summary>
internal sealed class PhononProvider : ITtsProvider
{
    public const string ProviderId = "phonon";

    /// <summary>The same chunk budget Edge uses, so switching providers never re-chunks a book.</summary>
    public const int ChunkLimitCharacters = 2000;

    /// <summary>24 kHz mono 16-bit PCM, the only format ptts writes.</summary>
    public static readonly TtsAudioFormat NativeFormat = new("wav", 24000, 1, bitsPerSample: 16);

    private static readonly string[] NoControls = [];

    private readonly PhononProviderOptions _options;
    private readonly PhononChild _child;
    private readonly PhononCustomVoiceCatalog? _custom;
    private readonly Lazy<ComputeCapabilityProbeResult> _capability;

    public PhononProvider(PhononProviderOptions options)
        : this(options, NvidiaSmiComputeCapabilityProbe.Instance)
    {
    }

    internal PhononProvider(PhononProviderOptions options, IComputeCapabilityProbe capabilityProbe)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(capabilityProbe);
        if (options.LaunchPlan.Slots.Count == 0)
        {
            throw new ArgumentException(
                "A Phonon launch plan must have at least one slot.", nameof(options));
        }
        _options = options;
        _child = new PhononChild(options);
        _custom = string.IsNullOrWhiteSpace(options.CustomVoiceAreaRoot)
            || string.IsNullOrWhiteSpace(options.CustomCatalogRoot)
            ? null
            : new PhononCustomVoiceCatalog(options.CustomVoiceAreaRoot, options.CustomCatalogRoot);
        // At most one question per provider, and only when the CUDA asset check reaches it.
        _capability = new Lazy<ComputeCapabilityProbeResult>(
            () => capabilityProbe.Probe(NvidiaSmiComputeCapabilityProbe.ProbeDeadline),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Static provider description. The provider declares that its failures may be retried, so a
    /// transient child crash or empty synthesis retries once, while the shared retry policy keeps
    /// invalid requests, unusable voices, and local output failures non-retryable. Its voices may
    /// serve as a fallback voice, and a cast using it requires no fallback voices.
    /// </summary>
    public TtsProviderDescription Describe()
    {
        string? missing = MissingAsset();
        return new TtsProviderDescription(
            ProviderId,
            OnlineRequired: false,
            ChunkLimitCharacters,
            NativeFormat,
            Device: _options.Variant.Device,
            RuntimeRevision: _options.Variant.Revision,
            UsableConcurrency: _options.LaunchPlan.ChildCount,
            SupportedControls: NoControls,
            Available: missing is null,
            AvailabilityReason: missing,
            Policy: new TtsProviderPolicy(
                FailureMayBeRetried: true, MayServeAsFallback: true, RequiresFallbackVoices: false));
    }

    /// <summary>
    /// The pinned catalogue, read from disk on every call: it is a local file of a few hundred
    /// rows, so a re-read costs nothing and a runtime replaced under the app is picked up. When a
    /// custom voice area is wired, every catalog read refreshes its staged copy and appends the
    /// custom rows after the built-in ones, marked BuiltIn false and carrying the pinned revision.
    /// It never reports staleness, because there is no upstream that could have moved.
    /// </summary>
    public TtsCatalogResult Catalog(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string path = _options.CatalogPath;
        if (!File.Exists(path))
        {
            throw new TtsFailedException(
                $"The pinned Phonon catalogue is missing: {path}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }
        TtsCatalogResult shipped = PhononCatalog.Read(path, _options.SourceRevision);
        if (_custom is not { } custom)
            return shipped;
        try
        {
            PhononCustomVoiceStage stage = custom.Refresh(shipped.SourceRevision);
            return new TtsCatalogResult(
                [.. shipped.Records, .. stage.Records], shipped.SourceRevision, shipped.RetrievedAt);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new TtsFailedException(
                $"The custom Phonon voice catalog could not be staged: {failure.Message}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }
    }

    /// <summary>
    /// Synthesizes one text chunk into the caller-owned destination path and reports the duration
    /// the written header states. A foreign voice, non-default settings, blank or oversized text,
    /// and a runtime missing its tool, checkpoint, or voice asset are all rejected before a child
    /// starts; the commit path measures the file again, so this duration is never a guess.
    /// </summary>
    public TtsSynthesisResult Synthesize(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        if (request.Voice.Provider != ProviderId)
        {
            throw new TtsFailedException(
                $"Phonon synthesis needs a {ProviderId} voice reference, got provider '{request.Voice.Provider}'.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (settings.Volume is not null
            || settings.Pitch is not null
            || !settings.TryEffectiveSpeed(out double? speedFactor)
            || speedFactor is { } spoken && spoken != 1.0)
        {
            throw new TtsFailedException(
                "Phonon synthesis supports provider defaults only: ptts takes no rate, volume, or pitch control, so a non-default speed is rejected instead of ignored.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new TtsFailedException(
                "Phonon synthesis needs a nonempty text chunk.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        int scalars = UnicodeText.ScalarCount(request.Text);
        if (scalars > ChunkLimitCharacters)
        {
            throw new TtsFailedException(
                $"Phonon text chunk is {scalars} Unicode characters; the chunk limit is {ChunkLimitCharacters}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
        }
        if (MissingAsset() is { } missing)
        {
            throw new TtsFailedException(missing, TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }

        // A custom voice runs against the staged catalog: ptts resolves a JSONL row's filename
        // inside the catalog folder it is given, so the staged copy is the only path it accepts.
        // A known custom ID that failed its folder read is named with that reason instead of
        // reaching ptts; an unknown ID falls through to the built-in checks and ptts's own
        // rejection, because ptts is the authority on what a voice ID means.
        string? voiceCatalog = null;
        if (_custom is { } custom)
        {
            PhononCustomVoiceStage stage = Stage(custom, _options.SourceRevision);
            if (stage.StagedAssets.TryGetValue(request.Voice.VoiceId, out string? staged))
            {
                voiceCatalog = stage.CatalogDirectory;
            }
            else
            {
                PhononCustomVoiceFolder? damaged = custom.Read().FirstOrDefault(
                    folder => folder.VoiceId == request.Voice.VoiceId && !folder.IsUsable);
                if (damaged is not null)
                {
                    throw new TtsFailedException(
                        $"The custom Phonon voice '{request.Voice.VoiceId}' is unavailable: {damaged.ProblemReason}",
                        TtsFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable);
                }
            }
        }

        if (voiceCatalog is null
            && !File.Exists(_options.VoiceAssetPath(request.Voice.VoiceId))
            && CatalogNames(request.Voice.VoiceId))
        {
            throw new TtsFailedException(
                $"The catalogue names Phonon voice '{request.Voice.VoiceId}' but its asset is missing: "
                + $"{_options.VoiceAssetPath(request.Voice.VoiceId)}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }

        cancellation.ThrowIfCancellationRequested();
        _child.Run(request.Voice.VoiceId, request.Text, request.DestinationPath, cancellation, voiceCatalog);
        return Complete(request, request.DestinationPath);
    }

    private static PhononCustomVoiceStage Stage(PhononCustomVoiceCatalog custom, string sourceRevision)
    {
        try
        {
            return custom.Refresh(sourceRevision);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new TtsFailedException(
                $"The custom Phonon voice catalog could not be staged: {failure.Message}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }
    }

    /// <summary>
    /// The result for a child that exited cleanly: the duration is read from the file it wrote, so
    /// the provider never reports a number it did not measure. A file the declared format does not
    /// describe is a local output failure rather than a synthesis one, because the child made no
    /// claim to weigh against it — nothing about the text or the voice is left to retry.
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
            throw new TtsFailedException(
                $"ptts wrote a file the declared WAV format does not describe: {ex.Message}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.LocalOutput);
        }
        return new TtsSynthesisResult(request.Voice, audioPath, NativeFormat, measured.DurationSeconds);
    }

    /// <summary>
    /// The first reason the runtime cannot synthesize here, in the order a chunk would need it, or
    /// null when it can. The CUDA runtime's libraries come after the executable and before the
    /// weights, because ptts loads them first. A missing asset names its path, because a staged
    /// runtime the user moved is the likeliest cause. Once every CUDA asset is present, the device
    /// mode's compute capability floor is checked with one bounded probe, so a pre-Ampere card is
    /// reported unavailable here instead of failing inside the first chunk.
    /// </summary>
    private string? MissingAsset()
    {
        string executable = _options.Variant.ExecutablePath;
        if (!File.Exists(executable))
            return $"The Phonon runtime is missing {_options.Variant.ExecutableName}: {executable}.";
        foreach (string library in _options.Variant.RequiredLibraries)
        {
            string path = Path.Combine(_options.Variant.RuntimeDirectory, library);
            if (!File.Exists(path))
                return $"The Phonon runtime is missing {library}: {path}.";
        }
        string weights = _options.Variant.WeightsPath;
        if (!File.Exists(weights))
            return $"The Phonon checkpoint is missing {_options.Variant.WeightsFile}: {weights}.";
        if (!File.Exists(_options.CatalogPath))
            return $"The Phonon voice catalogue is missing: {_options.CatalogPath}.";
        if (_options.Variant.Kind == PhononDevice.Cuda)
            return CapabilityUnavailable(_capability.Value);
        return null;
    }

    /// <summary>
    /// The reason a CUDA machine below the kernel floor is unavailable, or null when the probe
    /// reports a capability the pinned kernels cover. Every other probe outcome is unavailable too,
    /// because an unknown capability cannot be promised to run.
    /// </summary>
    private static string? CapabilityUnavailable(ComputeCapabilityProbeResult capability)
    {
        string floor = PhononRuntimeVariant.MinimumCudaComputeCapability.ToString(2);
        string prefix = $"The CUDA Phonon runtime needs compute capability {floor} or newer";
        return capability.Status switch
        {
            ComputeCapabilityProbeStatus.Reported
                when capability.Capability >= PhononRuntimeVariant.MinimumCudaComputeCapability => null,
            ComputeCapabilityProbeStatus.Reported =>
                $"{prefix}; this machine reports {capability.Capability!.ToString(2)}.",
            ComputeCapabilityProbeStatus.Missing =>
                $"{prefix}; nvidia-smi was not found, so this machine's capability is unknown.",
            ComputeCapabilityProbeStatus.Failed =>
                $"{prefix}; nvidia-smi failed to report this machine's capability: {capability.Evidence}.",
            ComputeCapabilityProbeStatus.TimedOut =>
                $"{prefix}; nvidia-smi did not answer within "
                + $"{NvidiaSmiComputeCapabilityProbe.ProbeDeadline.TotalSeconds:0} seconds.",
            ComputeCapabilityProbeStatus.NoValue =>
                $"{prefix}; nvidia-smi reported no compute capability for this machine.",
            ComputeCapabilityProbeStatus.Malformed =>
                $"{prefix}; nvidia-smi reported an unreadable compute capability: '{capability.Evidence}'.",
            _ => $"{prefix}; this machine's capability could not be determined.",
        };
    }

    /// <summary>
    /// Whether the pinned catalogue holds the voice, so a missing asset is reported as the catalogue
    /// disagreement it is; an id the catalogue never had is left for ptts to reject, because ptts is
    /// the authority on what a voice id means.
    /// </summary>
    private bool CatalogNames(string voiceId)
    {
        if (!File.Exists(_options.CatalogPath))
            return false;
        try
        {
            return PhononCatalog.Read(_options.CatalogPath, _options.SourceRevision).Records
                .Any(record => string.Equals(record.Reference.VoiceId, voiceId, StringComparison.Ordinal));
        }
        catch (IOException)
        {
            return false;
        }
    }
}
