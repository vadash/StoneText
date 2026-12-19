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

/// <summary>
/// The scripted export encoder for fast seam tests. It writes a self-describing fake part whose
/// bytes carry the measured member duration, so a later Inspect (even from another encoder
/// instance) validates the same facts the real bundled encoder would. It records every request
/// and its maximum in-flight count, and never spawns a process.
/// </summary>
internal sealed class ScriptedOpusEncoder : IOpusPartEncoder
{
    private const string Magic = "OPUSFAKE\n";

    private readonly object _lock = new();
    private readonly List<PartEncodingRequest> _requests = [];
    private int _inFlight;
    private int _maxInFlight;
    private long _lastSize;

    public Func<PartEncodingRequest, CancellationToken, EncodedPart>? Handler { get; set; }

    public Func<string, CancellationToken, EncodedPart>? InspectHandler { get; set; }

    public IReadOnlyList<PartEncodingRequest> Requests
    {
        get
        {
            lock (_lock)
                return _requests.ToArray();
        }
    }

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    public long LastSize => Interlocked.Read(ref _lastSize);

    public EncodedPart Encode(PartEncodingRequest request, CancellationToken cancellation)
    {
        lock (_lock)
            _requests.Add(request);
        int inFlight = Interlocked.Increment(ref _inFlight);
        int observed = Volatile.Read(ref _maxInFlight);
        while (inFlight > observed)
        {
            int previous = Interlocked.CompareExchange(ref _maxInFlight, inFlight, observed);
            if (previous == observed)
                break;
            observed = previous;
        }
        try
        {
            cancellation.ThrowIfCancellationRequested();
            return (Handler ?? DefaultEncode)(request, cancellation);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public EncodedPart Inspect(string path, PartTagExpectation expected, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return InspectHandler?.Invoke(path, cancellation) ?? DefaultInspect(path);
    }

    public void Dispose()
    {
    }

    private EncodedPart DefaultEncode(PartEncodingRequest request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        double duration = request.SourceAudioPaths.Sum(ConversionTestSupport.MeasuredDurationOf)
            + GapSecondsOf(request);
        EncodedPart part = WritePart(request, duration);
        Interlocked.Exchange(ref _lastSize, part.SizeBytes);
        return part;
    }

    /// <summary>The silence one request asks the encoder to add after its sources.</summary>
    public static double GapSecondsOf(PartEncodingRequest request) =>
        request.GapAfterSourceMs.Sum() / 1000.0;

    /// <summary>Writes a self-describing fake part with the given measured duration.</summary>
    public static EncodedPart WritePart(PartEncodingRequest request, double duration)
    {
        byte[] payload = [.. Encoding.ASCII.GetBytes(Magic), .. BitConverter.GetBytes(duration)];
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, payload);
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = request.EffectiveTitle,
            ["track"] = request.TrackNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(request.Album))
            tags["album"] = request.Album.Trim();
        if (!string.IsNullOrWhiteSpace(request.Artist))
            tags["artist"] = request.Artist.Trim();
        if (request.TrackTotal is { } trackTotal)
            tags["tracktotal"] = trackTotal.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(request.CoverImagePath))
            tags["metadata_block_picture"] = Path.GetExtension(request.CoverImagePath);
        return new EncodedPart("ogg", "opus", 48000, 1, duration, payload.Length, tags);
    }

    private static EncodedPart DefaultInspect(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < Magic.Length + sizeof(double)
            || Encoding.ASCII.GetString(bytes, 0, Magic.Length) != Magic)
        {
            throw new OpusEncodingException("The file is not a scripted Ogg Opus part.");
        }
        double duration = BitConverter.ToDouble(bytes, Magic.Length);
        return new EncodedPart(
            "ogg", "opus", 48000, 1, duration, bytes.Length,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }
}
