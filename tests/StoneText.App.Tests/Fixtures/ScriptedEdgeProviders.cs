using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Fixtures;

/// <summary>A provider whose catalog fails and which records any synthesis request it receives.</summary>
internal sealed class FailingCatalogProvider : IEdgeSpeechProvider
{
    public List<EdgeSynthesisRequest> Requests { get; } = [];

    public EdgeCatalogResult Catalog(CancellationToken cancellation) =>
        throw new EdgeFailedException("The voice catalog is unavailable.", EdgeFailureKind.WorkerReported);

    public EdgeSynthesisResult Synthesize(
        EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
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
    EdgeCatalogResult catalog,
    Func<EdgeSynthesisRequest, EdgeSynthesisSettings, CancellationToken, EdgeSynthesisResult> synthesize) : IEdgeSpeechProvider
{
    private readonly List<EdgeSynthesisRequest> _requests = [];

    private int _catalogCalls;
    private int _inFlight;
    private int _maxInFlight;

    public IReadOnlyList<EdgeSynthesisRequest> Requests
    {
        get
        {
            lock (_requests)
                return _requests.ToArray();
        }
    }

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    /// <summary>How often the catalog was read; an offline resume proves this stays zero.</summary>
    public int CatalogCalls => Volatile.Read(ref _catalogCalls);

    public EdgeCatalogResult Catalog(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _catalogCalls);
        return catalog;
    }

    public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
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

    public static EdgeSynthesisResult Result(EdgeSynthesisRequest request, int frames) => new(
        request.Voice,
        request.DestinationPath,
        EdgeProvider.OutputContainer,
        ConversionTestSupport.NativeSampleRateHz,
        EdgeProvider.OutputChannels,
        ConversionTestSupport.NativeBitrateBps,
        frames * ConversionTestSupport.NativeFrameSeconds);

    /// <summary>Writes the given bytes and reports the declared duration the caller names.</summary>
    public static Func<EdgeSynthesisRequest, EdgeSynthesisSettings, CancellationToken, EdgeSynthesisResult> Writing(
        byte[] audio, int declaredFrames)
    {
        return (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, audio);
            return Result(request, declaredFrames);
        };
    }
}

/// <summary>Routes the catalog and synthesis to two providers, as the real fixture workers need
/// one process mode per operation.</summary>
internal sealed class RoutedProvider(IEdgeSpeechProvider catalog, IEdgeSpeechProvider synth) : IEdgeSpeechProvider
{
    public EdgeCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

    public EdgeSynthesisResult Synthesize(
        EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation) =>
        synth.Synthesize(request, settings, cancellation);
}
