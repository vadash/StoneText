using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Fixtures;

/// <summary>The Edge identity every scripted provider reports, so a test's scheduling
/// assertions keep the real chunk limit and a request width the test controls.</summary>
internal static class ScriptedProviderDescriptions
{
    /// <summary>The Edge runtime revision every scripted Edge description reports.</summary>
    public const string EdgeRuntimeRevision = "fixture-runtime-edge";

    /// <summary>The offline WAV runtime revision every scripted offline description reports.</summary>
    public const string OfflineRuntimeRevision = "fixture-runtime-cpu";

    /// <summary>The device the offline WAV provider reports.</summary>
    public const string OfflineDevice = "cpu";

    /// <summary>The retry and fallback facts the real Edge provider declares.</summary>
    public static TtsProviderPolicy EdgePolicy { get; } = new(
        FailureMayBeRetried: true, MayServeAsFallback: false, RequiresFallbackVoices: true);

    /// <summary>The retry and fallback facts the real Phonon provider declares.</summary>
    public static TtsProviderPolicy OfflinePolicy { get; } = new(
        FailureMayBeRetried: false, MayServeAsFallback: true, RequiresFallbackVoices: false);

    /// <summary>The scripted Edge description: the real identity, with a fixture width of two
    /// requests that a scheduling test can pin or override instead of the provider's configuration.</summary>
    public static TtsProviderDescription Edge => new(
        EdgeProvider.ProviderId,
        OnlineRequired: true,
        EdgeProvider.ChunkLimitCharacters,
        EdgeProvider.NativeFormat,
        Device: null,
        RuntimeRevision: EdgeRuntimeRevision,
        UsableConcurrency: 2,
        SupportedControls: [],
        Available: true,
        AvailabilityReason: null,
        Policy: EdgePolicy);

    /// <summary>The Edge description with the given usable concurrency, so a test can pin the
    /// request width its scenario depends on instead of the provider's own maximum.</summary>
    public static TtsProviderDescription EdgeWithConcurrency(int usableConcurrency) =>
        Edge with { UsableConcurrency = usableConcurrency };

    /// <summary>A local CPU provider description with a distinct id and a test-chosen request width.</summary>
    public static TtsProviderDescription Local(string providerId, int usableConcurrency = 1) =>
        Wav with
        {
            ProviderId = providerId,
            UsableConcurrency = usableConcurrency,
            Policy = TtsProviderPolicy.None,
        };

    /// <summary>A local CUDA provider description with a distinct id and a test-chosen request width.</summary>
    public static TtsProviderDescription Cuda(string providerId, int usableConcurrency = 1) =>
        Local(providerId, usableConcurrency) with { Device = SynthesisGroups.CudaDevice };

    /// <summary>An online provider description with a distinct id and a test-chosen request width.</summary>
    public static TtsProviderDescription Online(string providerId, int usableConcurrency = 1) =>
        Edge with
        {
            ProviderId = providerId,
            Device = null,
            UsableConcurrency = usableConcurrency,
            Policy = TtsProviderPolicy.None,
        };

    /// <summary>The second wired provider: an offline provider that writes PCM WAV, so a test can
    /// prove the pipeline follows the container its provider declares rather than the MP3 one.</summary>
    public static TtsProviderDescription Wav => new(
        WavProviderId,
        OnlineRequired: false,
        ChunkLimitCharacters: 1200,
        NativeFormat: WavFormat,
        Device: OfflineDevice,
        RuntimeRevision: OfflineRuntimeRevision,
        UsableConcurrency: 1,
        SupportedControls: [],
        Available: true,
        AvailabilityReason: null,
        Policy: OfflinePolicy);

    public const string WavProviderId = "phonon";

    /// <summary>The two gendered offline voices the fixed fallback rows reserve.</summary>
    public const string FemaleFallbackVoice = "fallback-female";

    public const string MaleFallbackVoice = "fallback-male";

    public static readonly TtsAudioFormat WavFormat = new("wav", sampleRateHz: 24000, channels: 1, bitsPerSample: 16);

    /// <summary>
    /// The two fallback voices the fixed rows reserve, with the genders those rows need. A casting
    /// test that wants the fallback reservation proved needs the real metadata gender, which the
    /// generic catalog helpers never carry.
    /// </summary>
    public static TtsCatalogResult FallbackVoices() => new(
        [
            FallbackRecord(FemaleFallbackVoice, VoiceGender.Female),
            FallbackRecord(MaleFallbackVoice, VoiceGender.Male),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    /// <summary>
    /// The offline provider a casting test binds: it publishes the two fallback voices, or the
    /// voices the caller names, and refuses to synthesize, because a casting test stops at the
    /// cast.
    /// </summary>
    public static ScriptedProvider OfflineCastingProvider(TtsCatalogResult? catalog = null) => new(
        catalog ?? FallbackVoices(),
        (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
            throw new NotSupportedException("A casting test never synthesizes."),
        Wav);

    /// <summary>A catalog of offline voices with the genders a two-provider cast needs.</summary>
    public static TtsCatalogResult OfflineVoices(params (string VoiceId, VoiceGender Gender)[] voices) => new(
        [.. voices.Select(voice => FallbackRecord(voice.VoiceId, voice.Gender))],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord FallbackRecord(string voiceId, VoiceGender gender) => new(
        new VoiceReference(WavProviderId, voiceId),
        BuiltIn: true,
        voiceId,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog-1",
        Available: true,
        ProblemReason: null);

    /// <summary>
    /// The registry a casting test binds: the provider under test plus the offline provider that
    /// publishes the two fallback voices. The fallback rows are speaking roles, so a casting
    /// test that needs them assigned needs that provider wired.
    /// </summary>
    public static TtsProviderRegistry CastingRegistry(ITtsProvider online) =>
        new(online, OfflineCastingProvider());
}

/// <summary>A provider whose catalog fails and which records any synthesis request it receives.</summary>
internal sealed class FailingCatalogProvider : ITtsProvider
{
    public List<TtsSynthesisRequest> Requests { get; } = [];

    public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

    public TtsCatalogResult Catalog(CancellationToken cancellation) =>
        throw new TtsFailedException("The voice catalog is unavailable.", TtsFailureKind.WorkerReported);

    public TtsSynthesisResult Synthesize(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        Requests.Add(request);
        throw new InvalidOperationException("No synthesis request may run after a catalog failure.");
    }
}

/// <summary>
/// A speech provider bound by the conversion tests: a canned catalog plus a scripted
/// <see cref="Synthesize"/> body that writes the bytes the test decides.
/// </summary>
internal sealed class ScriptedProvider(
    TtsCatalogResult catalog,
    Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> synthesize,
    TtsProviderDescription? description = null,
    Action? released = null) : ITtsProvider
{
    private readonly List<TtsSynthesisRequest> _requests = [];

    private int _catalogCalls;
    private int _inFlight;
    private int _maxInFlight;
    private int _releaseCount;

    public IReadOnlyList<TtsSynthesisRequest> Requests
    {
        get
        {
            lock (_requests)
                return _requests.ToArray();
        }
    }

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    /// <summary>How often the run released this provider's resident workers.</summary>
    public int ReleaseCount => Volatile.Read(ref _releaseCount);

    /// <summary>How often the catalog was read; an offline resume proves this stays zero.</summary>
    public int CatalogCalls => Volatile.Read(ref _catalogCalls);

    public TtsProviderDescription Describe() => description ?? ScriptedProviderDescriptions.Edge;

    public TtsCatalogResult Catalog(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _catalogCalls);
        return catalog;
    }

    public void ReleaseWorkers()
    {
        Interlocked.Increment(ref _releaseCount);
        released?.Invoke();
    }

    public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        lock (_requests)
            _requests.Add(request);
        int inFlight = Interlocked.Increment(ref _inFlight);
        int maxInFlight = Volatile.Read(ref _maxInFlight);
        while (inFlight > maxInFlight)
        {
            int observed = Interlocked.CompareExchange(ref _maxInFlight, inFlight, maxInFlight);
            if (observed == maxInFlight)
                break;
            maxInFlight = observed;
        }

        try
        {
            return synthesize(request, settings, cancellation);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public static TtsSynthesisResult Result(TtsSynthesisRequest request, int frames) => new(
        request.Voice,
        request.DestinationPath,
        EdgeProvider.NativeFormat,
        frames * ConversionTestSupport.NativeFrameSeconds);

    /// <summary>The declared result of a provider that writes PCM WAV: the samples it claims, at
    /// the WAV format's rate, and no bitrate at all.</summary>
    public static TtsSynthesisResult WavResult(TtsSynthesisRequest request, int samples) => new(
        request.Voice,
        request.DestinationPath,
        ScriptedProviderDescriptions.WavFormat,
        samples / (double)ScriptedProviderDescriptions.WavFormat.SampleRateHz);

    /// <summary>Writes the given bytes and reports the declared duration the caller names.</summary>
    public static Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Writing(
        byte[] audio, int declaredFrames)
    {
        return (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, audio);
            return Result(request, declaredFrames);
        };
    }

    /// <summary>Writes the given WAV bytes and reports the declared sample count the caller names.</summary>
    public static Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> WavWriting(
        byte[] audio, int declaredSamples)
    {
        return (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, audio);
            return WavResult(request, declaredSamples);
        };
    }
}

/// <summary>Routes the catalog and synthesis to two providers, as the real fixture workers need
/// one process mode per operation.</summary>
internal sealed class RoutedProvider(
    ITtsProvider catalog, ITtsProvider synth, TtsProviderDescription? description = null) : ITtsProvider
{
    public TtsProviderDescription Describe() => description ?? ScriptedProviderDescriptions.Edge;

    public TtsCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

    public TtsSynthesisResult Synthesize(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        synth.Synthesize(request, settings, cancellation);
}
