using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Serilog;
using StoneText.App.Conversion;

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

    /// <summary>The linear gain in dB to apply to each source before its gap and concat, aligned with <see cref="SourceAudioPaths"/>. Empty means every source is encoded at its original level.</summary>
    public IReadOnlyList<double> InputGainDb { get; init; } = [];

    /// <summary>
    /// Whether each source's leading and trailing silence below -42 dBFS is trimmed and both
    /// edges receive a 10 ms fade before leveling and its seam gap. False keeps every source's
    /// native edges untouched.
    /// </summary>
    public bool TrimChunkEdges { get; init; }

    /// <summary>
    /// The fixed-order audio chain to run on the concatenated stream inside the one encode, as a
    /// comma-joined FFmpeg filter chain. Empty means the graph ends at the concat. When
    /// <see cref="TwoPassLoudnorm"/> is true this is the single-pass fallback chain.
    /// </summary>
    public string ChainFilter { get; init; } = "";

    /// <summary>Whether the chain runs a measured two-pass linear loudnorm instead of its single-pass fallback.</summary>
    public bool TwoPassLoudnorm { get; init; }

    /// <summary>The chain stages before loudnorm, as a comma-joined FFmpeg filter chain.</summary>
    public string LoudnormPreChainFilter { get; init; } = "";

    /// <summary>The chain stages after loudnorm, as a comma-joined FFmpeg filter chain.</summary>
    public string LoudnormPostChainFilter { get; init; } = "";

    /// <summary>The integrated loudness target in LUFS for loudnorm.</summary>
    public double TargetLoudnessLufs { get; init; } = OutputPolicy.DefaultTargetLoudnessLufs;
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
/// gap pads its source's normalized stream with silence of that exact length inside the graph
/// before the concat, so no extra FFmpeg input is needed. A requested audio chain then runs on
/// that concatenated stream at 24 kHz inside one encode; two-pass loudnorm adds an analysis pass
/// to the null muxer before that encode, so the part still has one lossy encode and no
/// intermediate audio file. The graph
/// travels in a script file because the concat demuxer adopted the first file's stream
/// parameters and then reported success while dropping samples from the rest (#61). libopus
/// encodes that one output stream once: mono, VBR on, the frozen nominal bitrate and compression
/// level, application audio, and no min/max rate or thread tuning. Metadata starts empty, so no
/// inherited chapter or EPUB tag survives; only the numeric title and a consecutive track number
/// are written. The result is probed with the bundled FFprobe before it can be committed.
/// </summary>
internal sealed class BundledOpusPartEncoder(FfmpegTools tools) : IOpusPartEncoder
{
    private static readonly ILogger Log = Serilog.Log.ForContext<BundledOpusPartEncoder>();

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
        string fileName = Path.GetFileName(request.DestinationPath);
        Log.Debug(
            "Part encode started: {PartTitle}, {ChunkCount} chunks, {FileName}.",
            request.Title,
            request.SourceAudioPaths.Count,
            fileName);
        Stopwatch elapsed = Stopwatch.StartNew();
        string graphToken = Guid.NewGuid().ToString("N");
        string graphPath = FilterGraphPath(request.WorkDirectory, request.DestinationPath, graphToken);
        string analysisGraphPath = AnalysisGraphPath(request.WorkDirectory, request.DestinationPath, graphToken);
        try
        {
            if (request.TwoPassLoudnorm && TryMeasure(request, analysisGraphPath, cancellation, out LoudnormMeasurement? measurement))
                WriteLinearFilterGraph(graphPath, request, measurement!);
            else
                WriteFilterGraph(graphPath, request);
            RunEncode(request, graphPath, cancellation);
            EncodedPart measured = Probe(request.DestinationPath, cancellation);
            AssertMatchesPolicy(measured, request);
            Log.Debug(
                "Part encode finished: {PartTitle}, {ChunkCount} chunks, {FileName}, {ElapsedMs} ms.",
                request.Title,
                request.SourceAudioPaths.Count,
                fileName,
                elapsed.ElapsedMilliseconds);
            return measured;
        }
        finally
        {
            DeleteGraph(graphPath);
            DeleteGraph(analysisGraphPath);
        }
    }

    public EncodedPart Inspect(string path, string expectedTitle, int expectedTrack, CancellationToken cancellation)
    {
        EncodedPart measured = Probe(path, cancellation);
        AssertDeclaredTags(measured, expectedTitle, expectedTrack);
        return measured;
    }

    public void Dispose() => _process.Dispose();

    /// <summary>
    /// Writes the single-pass filter graph of a part, used when two-pass loudnorm is off or its
    /// measurement is unusable. Per-source edge trimming runs on the native signal before
    /// leveling, so the -42 dBFS threshold sees the level the loudness measurement saw.
    /// Per-source leveling runs before the seam gap so the padded silence is never amplified, and
    /// a non-empty chain filters the concatenated stream at 24 kHz before libopus encodes it, so
    /// the encode stays one pass with one file.
    /// </summary>
    internal static void WriteFilterGraph(string graphPath, PartEncodingRequest request)
    {
        (List<string> lines, string concat) = BuildSourceGraph(request);
        // loudnorm creates a timestamp gap at its first 3 s window boundary; the Ogg muxer turns
        // that gap into a longer declared part duration. Rebuild timestamps from the sample count
        // after the chain so the container duration matches the audio that was actually encoded.
        lines.Add(request.ChainFilter.Length == 0
            ? concat + "[out]"
            : concat + "[cat];[cat]" + request.ChainFilter + ",asetpts=N/SR/TB[out]");
        WriteGraph(graphPath, lines);
    }

    internal static void WriteAnalysisFilterGraph(string graphPath, PartEncodingRequest request)
    {
        (List<string> lines, string concat) = BuildSourceGraph(request);
        string loudnorm = request.LoudnormPreChainFilter.Length == 0
            ? AudioChainFilter.LoudnormAnalysisFilter(request.TargetLoudnessLufs)
            : request.LoudnormPreChainFilter + "," + AudioChainFilter.LoudnormAnalysisFilter(request.TargetLoudnessLufs);
        lines.Add(concat + "[cat];[cat]" + loudnorm + "[out]");
        WriteGraph(graphPath, lines);
    }

    internal static void WriteLinearFilterGraph(
        string graphPath, PartEncodingRequest request, LoudnormMeasurement measurement)
    {
        (List<string> lines, string concat) = BuildSourceGraph(request);
        var filters = new List<string>(3);
        if (request.LoudnormPreChainFilter.Length > 0)
            filters.Add(request.LoudnormPreChainFilter);
        filters.Add(AudioChainFilter.LoudnormLinearFilter(request.TargetLoudnessLufs, measurement));
        if (request.LoudnormPostChainFilter.Length > 0)
            filters.Add(request.LoudnormPostChainFilter);
        lines.Add(concat + "[cat];[cat]" + string.Join(",", filters) + ",asetpts=N/SR/TB[out]");
        WriteGraph(graphPath, lines);
    }

    private static (List<string> Lines, string Concat) BuildSourceGraph(PartEncodingRequest request)
    {
        const string normalize = "aresample=24000,aformat=sample_fmts=fltp:sample_rates=24000:channel_layouts=mono";
        const string trimEdges =
            "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
            + "afade=t=in:d=0.01,areverse,"
            + "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
            + "afade=t=in:d=0.01,areverse";
        int sourceCount = request.SourceAudioPaths.Count;
        var labels = new List<string>(sourceCount);
        var lines = new List<string>(sourceCount + 1);
        for (int index = 0; index < sourceCount; index++)
        {
            string chain = normalize;
            if (request.TrimChunkEdges)
                chain += "," + trimEdges;
            chain += VolumeFilter(request, index);
            if (HasGap(request, index))
            {
                chain += ",apad=pad_dur="
                    + (request.GapAfterSourceMs[index] / 1000.0).ToString(CultureInfo.InvariantCulture);
                // Edge trimming can reduce a pure-silence source to zero frames, and apad on an
                // empty branch fails the graph with invalid data; rebuilding timestamps keeps the
                // padded silence usable by concat.
                if (request.TrimChunkEdges)
                    chain += ",asetpts=N/SR/TB";
            }
            lines.Add($"[{index}:a]{chain}[in{index}];");
            labels.Add($"[in{index}]");
        }
        string concat = $"{string.Join("", labels)}concat=n={sourceCount}:v=0:a=1";
        return (lines, concat);
    }

    private static void WriteGraph(string graphPath, List<string> lines) =>
        File.WriteAllLines(graphPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    private static bool HasGap(PartEncodingRequest request, int index) =>
        index < request.GapAfterSourceMs.Count && request.GapAfterSourceMs[index] > 0;

    private static string VolumeFilter(PartEncodingRequest request, int index)
    {
        if (index >= request.InputGainDb.Count)
            return "";
        double gainDb = request.InputGainDb[index];
        if (!double.IsFinite(gainDb) || Math.Abs(gainDb) < 0.05)
            return "";
        return ",volume=" + gainDb.ToString("0.##", CultureInfo.InvariantCulture) + "dB";
    }

    /// <summary>
    /// The filter-graph script path of one encode: the part stem keeps concurrent encodes of
    /// different parts apart, and the token makes every attempt its own file.
    /// </summary>
    internal static string FilterGraphPath(string workDirectory, string destinationPath, string graphToken) =>
        Path.Combine(workDirectory, $"part-{Path.GetFileNameWithoutExtension(destinationPath)}-{graphToken}.filtergraph");

    internal static string AnalysisGraphPath(string workDirectory, string destinationPath, string graphToken) =>
        Path.Combine(
            workDirectory,
            $"part-{Path.GetFileNameWithoutExtension(destinationPath)}-{graphToken}-analysis.filtergraph");

    private bool TryMeasure(
        PartEncodingRequest request,
        string analysisGraphPath,
        CancellationToken cancellation,
        out LoudnormMeasurement? measurement)
    {
        measurement = null;
        WriteAnalysisFilterGraph(analysisGraphPath, request);
        ToolRunResult result = _process.Run(
            tools.FfmpegPath,
            AnalysisArguments(request, analysisGraphPath),
            request.WorkDirectory,
            EncodeDeadline,
            cancellation);
        if (result.ExitCode != 0)
        {
            throw new OpusEncodingException(
                ToolErrorText.Append(
                    $"FFmpeg could not measure {request.Title}: exit {result.ExitCode}",
                    result.StandardError));
        }
        measurement = LoudnormMeasurement.TryParse(result.StandardError);
        if (measurement is null)
        {
            Log.Debug(
                "Two-pass loudnorm measurement for {PartTitle} was non-finite or unreadable; using single-pass loudnorm.",
                request.Title);
            return false;
        }
        return true;
    }

    private static void DeleteGraph(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>
    /// The exact FFmpeg argument vector for loudnorm's first pass: the fixed head, every ordered
    /// source, the analysis filter graph, and the null muxer so no audio file is written. Its
    /// JSON summary arrives on stderr.
    /// </summary>
    internal static List<string> AnalysisArguments(PartEncodingRequest request, string graphPath) =>
    [
        "-hide_banner",
        "-nostdin",
        "-y",
        .. request.SourceAudioPaths.SelectMany(source => new[] { "-i", Path.GetFullPath(source) }),
        "-/filter_complex", Path.GetFullPath(graphPath),
        "-map", "[out]",
        "-f", "null",
        "-",
    ];

    /// <summary>
    /// The exact FFmpeg argument vector one part encode hands the process, in order: the fixed
    /// head, every ordered source, the filter-graph script, and the output settings. The export
    /// planner measures this same vector, so a split decision mirrors what will actually spawn.
    /// </summary>
    internal static List<string> EncodeArguments(PartEncodingRequest request, string graphPath) =>
    [
        "-hide_banner",
        "-nostdin",
        "-y",
        .. request.SourceAudioPaths.SelectMany(source => new[] { "-i", Path.GetFullPath(source) }),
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
