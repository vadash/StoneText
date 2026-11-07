using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StoneText.App.Audio;

/// <summary>One chapter part's ordered native audio and the frozen Opus settings it is encoded with.</summary>
internal sealed record PartEncodingRequest(
    string DestinationPath,
    IReadOnlyList<string> SourceAudioPaths,
    string WorkDirectory,
    int NominalBitrateBps,
    int CompressionLevel,
    string Title,
    int TrackNumber)
{
    /// <summary>
    /// The silence to add after each source, in milliseconds, aligned with
    /// <see cref="SourceAudioPaths"/>. Empty means the part is encoded with no gaps.
    /// </summary>
    public IReadOnlyList<int> GapAfterSourceMs { get; init; } = [];
}

/// <summary>The measured result of one encoded part: what the container declares, not what was requested.</summary>
internal sealed record EncodedPart(
    string Container,
    string Codec,
    int SampleRateHz,
    int Channels,
    double DurationSeconds,
    long SizeBytes,
    IReadOnlyDictionary<string, string> Tags);

/// <summary>
/// The export encoder seam. The production binding is <see cref="BundledOpusPartEncoder"/>; the
/// behavioral tests bind a recording encoder so the workflow seam needs no process spawn.
/// </summary>
internal interface IOpusPartEncoder : IDisposable
{
    EncodedPart Encode(PartEncodingRequest request, CancellationToken cancellation);

    /// <summary>
    /// Inspects an existing part without re-encoding it: the declared format, the measured
    /// duration, and the player-visible tags a resumed export must find before reusing it.
    /// </summary>
    EncodedPart Inspect(string path, string expectedTitle, int expectedTrack, CancellationToken cancellation);
}

/// <summary>
/// One decode-to-encode pass through the bundled FFmpeg into Ogg Opus. Every ordered committed
/// native chunk is its own FFmpeg input, and one filter graph gives each input its own
/// normalization link (float planar, 24 kHz, mono) before a single concat joins those links into
/// one stream, so no byte-level joining and no intermediate audio file is needed. A requested
/// gap is one lavfi silence input of that exact length, normalized the same way and concatenated
/// after its chunk. The graph
/// travels in a script file because the concat demuxer adopted the first file's stream
/// parameters and then reported success while dropping samples from the rest (#61). libopus
/// encodes that one output stream once: mono, VBR on, the frozen nominal bitrate and compression
/// level, application audio, and no min/max rate or thread tuning. Metadata starts empty, so no
/// inherited chapter or EPUB tag survives; only the numeric title and a consecutive track number
/// are written. The result is probed with the bundled FFprobe and decoded once more with FFmpeg
/// before it can be committed.
/// </summary>
internal sealed class BundledOpusPartEncoder(FfmpegTools tools) : IOpusPartEncoder
{
    /// <summary>One part encode is short work; a runaway child is killed and named.</summary>
    public static readonly TimeSpan EncodeDeadline = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan ProbeDeadline = TimeSpan.FromMinutes(5);

    private readonly ToolProcess _process = new();

    public EncodedPart Encode(PartEncodingRequest request, CancellationToken cancellation)
    {
        if (request.SourceAudioPaths.Count == 0)
            throw new OpusEncodingException("A chapter part needs at least one committed chunk.");
        foreach (string source in request.SourceAudioPaths)
        {
            if (!File.Exists(source))
                throw new OpusEncodingException($"A committed chunk is missing before export: {source}");
        }

        Directory.CreateDirectory(request.WorkDirectory);
        string graphPath = FilterGraphPath(request.WorkDirectory, request.DestinationPath, Guid.NewGuid().ToString("N"));
        try
        {
            WriteFilterGraph(graphPath, request);
            RunEncode(request, graphPath, cancellation);
            EncodedPart measured = Probe(request.DestinationPath, cancellation);
            AssertMatchesPolicy(measured, request);
            VerifyDecodes(request.DestinationPath, cancellation);
            return measured;
        }
        finally
        {
            if (File.Exists(graphPath))
                File.Delete(graphPath);
        }
    }

    public EncodedPart EncodeChained(
        PartEncodingRequest request, string chainFilter, CancellationToken cancellation)
    {
        EncodedPart verified = Encode(request, cancellation);
        if (chainFilter.Length == 0)
            return verified;
        ApplyChain(request, chainFilter, cancellation);
        EncodedPart measured = Probe(request.DestinationPath, cancellation);
        AssertMatchesPolicy(measured, request);
        VerifyDecodes(request.DestinationPath, cancellation);
        return measured;
    }

    /// <summary>
    /// Runs the frozen chain over the already verified part in place: the same Opus settings,
    /// one audio-filter pass. An empty chain spawns no process and leaves the file untouched,
    /// so chain-off output is byte-identical to the first pass.
    /// </summary>
    internal void ApplyChain(PartEncodingRequest request, string chainFilter, CancellationToken cancellation)
    {
        if (chainFilter.Length == 0)
            return;
        string chainedPath = request.DestinationPath + ".chained.tmp";
        try
        {
            RunChain(request, chainFilter, chainedPath, cancellation);
            EncodedPart measured = Probe(chainedPath, cancellation);
            AssertMatchesPolicy(measured, request);
            VerifyDecodes(chainedPath, cancellation);
            if (File.Exists(request.DestinationPath))
                File.Delete(request.DestinationPath);
            File.Move(chainedPath, request.DestinationPath);
        }
        finally
        {
            if (File.Exists(chainedPath))
                File.Delete(chainedPath);
        }
    }

    public EncodedPart Inspect(string path, string expectedTitle, int expectedTrack, CancellationToken cancellation)
    {
        EncodedPart measured = Probe(path, cancellation);
        AssertDeclaredTags(measured, expectedTitle, expectedTrack);
        return measured;
    }

    public void Dispose() => _process.Dispose();

    private static void WriteFilterGraph(string graphPath, PartEncodingRequest request)
    {
        const string normalize = "aresample=24000,aformat=sample_fmts=fltp:sample_rates=24000:channel_layouts=mono";
        int sourceCount = request.SourceAudioPaths.Count;
        var labels = new List<string>(sourceCount * 2);
        var lines = new List<string>(sourceCount * 2 + 1);
        int gapInput = sourceCount;
        for (int index = 0; index < sourceCount; index++)
        {
            lines.Add($"[{index}:a]{normalize}[in{index}];");
            labels.Add($"[in{index}]");
            if (HasGap(request, index))
            {
                lines.Add($"[{gapInput}:a]{normalize}[gap{gapInput}];");
                labels.Add($"[gap{gapInput}]");
                gapInput++;
            }
        }
        lines.Add($"{string.Join("", labels)}concat=n={labels.Count}:v=0:a=1[out]");
        File.WriteAllLines(graphPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool HasGap(PartEncodingRequest request, int index) =>
        index < request.GapAfterSourceMs.Count && request.GapAfterSourceMs[index] > 0;

    private static IEnumerable<string> GapInputs(PartEncodingRequest request)
    {
        for (int index = 0; index < request.SourceAudioPaths.Count; index++)
        {
            if (!HasGap(request, index))
                continue;
            yield return "-f";
            yield return "lavfi";
            yield return "-t";
            yield return (request.GapAfterSourceMs[index] / 1000.0).ToString(CultureInfo.InvariantCulture);
            yield return "-i";
            yield return "anullsrc=channel_layout=mono:sample_rate=24000";
        }
    }

    /// <summary>
    /// The filter-graph script path of one encode: the part stem keeps concurrent encodes of
    /// different parts apart, and the token makes every attempt its own file.
    /// </summary>
    internal static string FilterGraphPath(string workDirectory, string destinationPath, string graphToken) =>
        Path.Combine(workDirectory, $"part-{Path.GetFileNameWithoutExtension(destinationPath)}-{graphToken}.filtergraph");

    /// <summary>
    /// The exact FFmpeg argument vector one part encode hands the process, in order: the fixed
    /// head, every ordered source, its seam silence, the filter-graph script, and the output
    /// settings. The export planner measures this same vector, so a split decision mirrors what
    /// will actually spawn.
    /// </summary>
    internal static List<string> EncodeArguments(PartEncodingRequest request, string graphPath) =>
    [
        "-hide_banner",
        "-nostdin",
        "-y",
        .. request.SourceAudioPaths.SelectMany(source => new[] { "-i", Path.GetFullPath(source) }),
        .. GapInputs(request),
        "-/filter_complex", Path.GetFullPath(graphPath),
        "-map", "[out]",
        "-map_metadata", "-1",
        "-c:a", "libopus",
        "-b:a", request.NominalBitrateBps.ToString(CultureInfo.InvariantCulture),
        "-vbr", "on",
        "-ac", "1",
        "-compression_level", request.CompressionLevel.ToString(CultureInfo.InvariantCulture),
        "-application", "audio",
        "-metadata", "title=" + request.Title,
        "-metadata", "track=" + request.TrackNumber.ToString(CultureInfo.InvariantCulture),
        "-f", "ogg",
        request.DestinationPath,
    ];

    private void RunEncode(PartEncodingRequest request, string graphPath, CancellationToken cancellation)
    {
        List<string> arguments = EncodeArguments(request, graphPath);
        ToolRunResult result = _process.Run(
            tools.FfmpegPath, arguments, request.WorkDirectory, EncodeDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new OpusEncodingException(
                ToolErrorText.Append($"FFmpeg could not encode {request.Title}: exit {result.ExitCode}", result.StandardError));
        }
    }

    private void RunChain(
        PartEncodingRequest request, string chainFilter, string chainedPath, CancellationToken cancellation)
    {
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-y",
            "-i", Path.GetFullPath(request.DestinationPath),
            "-af", chainFilter,
            "-map", "0:a",
            "-map_metadata", "-1",
            "-c:a", "libopus",
            "-b:a", request.NominalBitrateBps.ToString(CultureInfo.InvariantCulture),
            "-vbr", "on",
            "-ac", "1",
            "-compression_level", request.CompressionLevel.ToString(CultureInfo.InvariantCulture),
            "-application", "audio",
            "-metadata", "title=" + request.Title,
            "-metadata", "track=" + request.TrackNumber.ToString(CultureInfo.InvariantCulture),
            "-f", "ogg",
            chainedPath,
        ];
        ToolRunResult result = _process.Run(
            tools.FfmpegPath, arguments, request.WorkDirectory, EncodeDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new OpusEncodingException(
                ToolErrorText.Append($"FFmpeg could not process {request.Title}: exit {result.ExitCode}", result.StandardError));
        }
    }

    private EncodedPart Probe(string path, CancellationToken cancellation)
    {
        ToolRunResult result = _process.Run(
            tools.FfprobePath,
            [
                "-hide_banner",
                "-v", "error",
                "-show_entries", "stream=codec_name,channels,sample_rate,duration:stream_tags",
                "-show_entries", "format=format_name,duration",
                "-of", "json",
                path,
            ],
            Path.GetDirectoryName(path)!,
            ProbeDeadline,
            cancellation);
        if (result.ExitCode != 0)
        {
            throw new OpusEncodingException(
                ToolErrorText.Append(
                    $"FFprobe could not inspect {Path.GetFileName(path)}: exit {result.ExitCode}", result.StandardError));
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
            JsonElement root = document.RootElement;
            JsonElement stream = root.TryGetProperty("streams", out JsonElement streams)
                && streams.ValueKind == JsonValueKind.Array
                && streams.GetArrayLength() > 0
                    ? streams[0]
                    : throw new OpusEncodingException("FFprobe reported no audio stream for the encoded part.");
            JsonElement format = root.TryGetProperty("format", out JsonElement formatElement)
                ? formatElement
                : throw new OpusEncodingException("FFprobe reported no container for the encoded part.");

            string codec = ReadString(stream, "codec_name");
            int channels = ReadInt(stream, "channels");
            int sampleRate = ReadInt(stream, "sample_rate");
            double duration = ReadDouble(stream, "duration");
            if (duration <= 0)
                duration = ReadDouble(format, "duration");
            var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (stream.TryGetProperty("tags", out JsonElement tagElement) && tagElement.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in tagElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                        tags[property.Name] = property.Value.GetString() ?? "";
                }
            }

            return new EncodedPart(
                ReadString(format, "format_name"),
                codec,
                sampleRate,
                channels,
                duration,
                new FileInfo(path).Length,
                tags);
        }
        catch (JsonException ex)
        {
            throw new OpusEncodingException("FFprobe returned malformed JSON for the encoded part.", ex);
        }
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            ? value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : value.ToString()
            : "";

    private static int ReadInt(JsonElement element, string name) =>
        int.TryParse(ReadString(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;

    private static double ReadDouble(JsonElement element, string name) =>
        double.TryParse(ReadString(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : 0;

    private void VerifyDecodes(string path, CancellationToken cancellation)
    {
        ToolRunResult result = _process.Run(
            tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "null", "-"],
            Path.GetDirectoryName(path)!,
            ProbeDeadline,
            cancellation);
        if (result.ExitCode != 0)
        {
            throw new OpusEncodingException(
                ToolErrorText.Append(
                    $"The encoded part does not decode cleanly: exit {result.ExitCode}", result.StandardError));
        }
        if (result.StandardError.Length > 0)
            throw new OpusEncodingException(
                $"The encoded part reported decode errors: {ToolErrorText.Tail(result.StandardError)}");
    }

    private static void AssertMatchesPolicy(EncodedPart measured, PartEncodingRequest request)
    {
        if (!string.Equals(measured.Codec, "opus", StringComparison.Ordinal)
            || !measured.Container.Contains("ogg", StringComparison.OrdinalIgnoreCase))
        {
            throw new OpusEncodingException(
                $"The encoded part is {measured.Container}/{measured.Codec}, not Ogg Opus.");
        }
        if (measured.Channels != 1)
            throw new OpusEncodingException($"The encoded part has {measured.Channels} channels; the export is mono.");
        if (measured.SampleRateHz != 48000)
            throw new OpusEncodingException($"The encoded part decodes at {measured.SampleRateHz} Hz; Opus is 48 kHz.");
        if (measured.DurationSeconds <= 0)
            throw new OpusEncodingException("The encoded part has no positive duration.");

        AssertDeclaredTags(measured, request.Title, request.TrackNumber);
    }

    private static void AssertDeclaredTags(EncodedPart measured, string expectedTitle, int expectedTrack)
    {
        foreach (string key in measured.Tags.Keys)
        {
            if (!string.Equals(key, "encoder", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "title", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "track", StringComparison.OrdinalIgnoreCase))
            {
                throw new OpusEncodingException($"The encoded part carries an unexpected player tag '{key}'.");
            }
        }
        if (!measured.Tags.TryGetValue("title", out string? title)
            || !string.Equals(title, expectedTitle, StringComparison.Ordinal))
        {
            throw new OpusEncodingException($"The encoded part title is '{title ?? "<missing>"}'; expected '{expectedTitle}'.");
        }
        if (!measured.Tags.TryGetValue("track", out string? track)
            || track != expectedTrack.ToString(CultureInfo.InvariantCulture))
        {
            throw new OpusEncodingException(
                $"The encoded part track is '{track ?? "<missing>"}'; expected {expectedTrack}.");
        }
    }
}
