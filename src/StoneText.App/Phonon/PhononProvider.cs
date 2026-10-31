using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Text;

namespace StoneText.App.Phonon;

/// <summary>
/// The local Phonon text-to-speech provider: ptts.exe off the network, one child per chunk, each
/// pinned to a planned core. The runtime is a fixed bundle, so the provider is available exactly
/// when its pieces are on disk, the catalogue can never go stale, and the only capacity question is
/// how many planned cores may run a chunk at once. Everything the provider can check without
/// spawning a child it checks first, so a rejection never depends on ptts's wording.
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

    public PhononProvider(PhononProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.LaunchPlan.Slots.Count == 0)
        {
            throw new ArgumentException(
                "A Phonon launch plan must have at least one slot.", nameof(options));
        }
        _options = options;
        _child = new PhononChild(options);
    }

    /// <summary>
    /// Static provider description. The provider declares that its failures may not be retried,
    /// that its voices may serve as a fallback voice, and that a cast using it requires no
    /// fallback voices.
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
                FailureMayBeRetried: false, MayServeAsFallback: true, RequiresFallbackVoices: false));
    }

    /// <summary>
    /// The pinned catalogue, read from disk on every call: it is a local file of a few hundred
    /// rows, so a re-read costs nothing and a runtime replaced under the app is picked up. It never
    /// reports staleness, because there is no upstream that could have moved.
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
        return PhononCatalog.Read(path, _options.SourceRevision);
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
        if (settings != TtsSynthesisSettings.Default)
        {
            throw new TtsFailedException(
                "Phonon synthesis supports provider defaults only: ptts takes no rate, volume, or pitch control.",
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
        if (!File.Exists(_options.VoiceAssetPath(request.Voice.VoiceId)) && CatalogNames(request.Voice.VoiceId))
        {
            throw new TtsFailedException(
                $"The catalogue names Phonon voice '{request.Voice.VoiceId}' but its asset is missing: "
                + $"{_options.VoiceAssetPath(request.Voice.VoiceId)}.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.ProviderUnavailable);
        }

        cancellation.ThrowIfCancellationRequested();
        _child.Run(request.Voice.VoiceId, request.Text, request.DestinationPath, cancellation);
        return Complete(request, request.DestinationPath);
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
    /// The first runtime asset that is absent, in the order a chunk would need it, or null when the
    /// bundle is complete. The CUDA runtime's libraries come after the executable and before the
    /// weights, because ptts loads them first. The reason names the path, because a staged runtime
    /// the user moved is the likeliest cause.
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
        return null;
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
