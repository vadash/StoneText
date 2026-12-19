using System.Globalization;
using System.Text;
using System.Text.Json;
using StoneText.App.Persistence;

namespace StoneText.App.Audio;

/// <summary>One chapter's ordered part durations, the input of the chapter timestamp builder.</summary>
internal sealed record M4bChapterInput(string Title, IReadOnlyList<double> PartDurationsSeconds);

/// <summary>One chapter marker in milliseconds: a multi-part chapter is one marker spanning its parts.</summary>
internal sealed record M4bChapter(string Title, long StartMs, long EndMs);

/// <summary>The book tags and chapter markers one M4B file carries.</summary>
internal sealed record M4bBookMetadata(string Title, string? Artist, string Album, IReadOnlyList<M4bChapter> Chapters);

/// <summary>One finalization packaging job: the ordered AAC parts, the book metadata, and the optional cover.</summary>
internal sealed record M4bPackageRequest(
    string DestinationPath,
    IReadOnlyList<string> PartPaths,
    string WorkDirectory,
    M4bBookMetadata Metadata,
    string? CoverImagePath);

/// <summary>The probed facts of the packaged book: what the finished file declares, not what was requested.</summary>
internal sealed record M4bVerification(
    double DurationSeconds,
    int ChapterCount,
    string Codec,
    int SampleRateHz,
    int Channels);

/// <summary>A packaging or verification problem of the M4B file; finalization keeps the conversion resumable.</summary>
internal sealed class M4bPackagingException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// The final packaging seam. The production binding is <see cref="BundledM4bPackager"/>; tests bind
/// a recording fake so finalization needs no process spawn.
/// </summary>
internal interface IM4bPackager : IDisposable
{
    M4bVerification Package(M4bPackageRequest request, CancellationToken cancellation);
}

internal static class FfMetadata
{
    internal static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("=", "\\=", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal)
        .Replace("#", "\\#", StringComparison.Ordinal)
        .Replace("\r\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\n", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
}

/// <summary>
/// The pure ffmetadata document of one M4B book. Chapter timestamps aggregate every part of a
/// chapter into one marker, so a split chapter stays one chapter in the player and the markers
/// are monotonic by construction.
/// </summary>
internal static class M4bFfMetadata
{
    /// <summary>
    /// Builds the chapter markers from ordered part durations: each chapter starts where the
    /// previous one ended and ends after all of its parts, rounded to whole milliseconds. A
    /// chapter with no parts keeps no marker.
    /// </summary>
    public static IReadOnlyList<M4bChapter> BuildChapters(IReadOnlyList<M4bChapterInput> chapters)
    {
        var markers = new List<M4bChapter>(chapters.Count);
        long cursorMs = 0;
        foreach (M4bChapterInput chapter in chapters)
        {
            if (chapter.PartDurationsSeconds.Count == 0)
                continue;
            double seconds = chapter.PartDurationsSeconds.Sum();
            long spanMs = (long)Math.Round(seconds * 1000.0, MidpointRounding.AwayFromZero);
            long endMs = cursorMs + spanMs;
            if (endMs <= cursorMs)
                endMs = cursorMs + 1;
            markers.Add(new M4bChapter(chapter.Title, cursorMs, endMs));
            cursorMs = endMs;
        }
        return markers;
    }

    /// <summary>
    /// Writes the ffmetadata document: the book title, the artist when present, the album, and
    /// one chapter block per marker on the millisecond timebase. Values escape the ffmetadata
    /// separators so a title carrying them cannot break out of its line.
    /// </summary>
    public static string Build(M4bBookMetadata metadata)
    {
        var text = new StringBuilder();
        text.Append(";FFMETADATA1\n");
        text.Append("title=").Append(FfMetadata.Escape(metadata.Title)).Append('\n');
        if (!string.IsNullOrWhiteSpace(metadata.Artist))
            text.Append("artist=").Append(FfMetadata.Escape(metadata.Artist.Trim())).Append('\n');
        text.Append("album=").Append(FfMetadata.Escape(metadata.Album)).Append('\n');
        foreach (M4bChapter chapter in metadata.Chapters)
        {
            text.Append("[CHAPTER]\n");
            text.Append("TIMEBASE=1/1000\n");
            text.Append("START=").Append(chapter.StartMs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("END=").Append(chapter.EndMs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("title=").Append(FfMetadata.Escape(chapter.Title)).Append('\n');
        }
        return text.ToString();
    }
}

/// <summary>
/// One lossless remux of the ordered AAC parts into a single M4B book. The concat demuxer joins
/// the part files without decoding, the ffmetadata input supplies the book tags and chapter
/// markers, and the cover rides as an attached picture re-encoded to a codec the MP4 muxer
/// accepts (PNG stays PNG, every other cover becomes MJPEG). The finished file is probed with
/// the bundled FFprobe and only then moved into place, so a failed verification never leaves a
/// book the conversion would call finished.
/// </summary>
internal sealed class BundledM4bPackager(FfmpegTools tools) : IM4bPackager
{
    /// <summary>One remux copies streams, so it is short work; a runaway child is killed and named.</summary>
    public static readonly TimeSpan PackageDeadline = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan ProbeDeadline = TimeSpan.FromMinutes(5);

    private readonly ToolProcess _process = new();

    public M4bVerification Package(M4bPackageRequest request, CancellationToken cancellation)
    {
        if (request.PartPaths.Count == 0)
            throw new M4bPackagingException("An M4B book needs at least one AAC part.");
        foreach (string part in request.PartPaths)
        {
            if (!File.Exists(part))
                throw new M4bPackagingException($"An AAC part is missing before packaging: {part}");
        }
        if (!string.IsNullOrWhiteSpace(request.CoverImagePath)
            && (!File.Exists(request.CoverImagePath) || new FileInfo(request.CoverImagePath).Length == 0))
        {
            throw new M4bPackagingException(
                $"The cover image is missing or empty before packaging: {request.CoverImagePath}");
        }

        Directory.CreateDirectory(request.WorkDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.DestinationPath))!);
        string token = Guid.NewGuid().ToString("N");
        string listPath = Path.Combine(request.WorkDirectory, $"m4b-parts-{token}.txt");
        string metadataPath = Path.Combine(request.WorkDirectory, $"m4b-chapters-{token}.ffmeta");
        string temporary = AtomicFile.TemporarySibling(request.DestinationPath);
        try
        {
            WriteConcatList(request.PartPaths, listPath);
            File.WriteAllText(
                metadataPath,
                M4bFfMetadata.Build(request.Metadata),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ToolRunResult result = _process.Run(
                tools.FfmpegPath,
                RemuxArguments(request, listPath, metadataPath, temporary),
                request.WorkDirectory,
                PackageDeadline,
                cancellation);
            if (result.ExitCode != 0)
            {
                throw new M4bPackagingException(
                    ToolErrorText.Append(
                        $"FFmpeg could not package {Path.GetFileName(request.DestinationPath)}: exit {result.ExitCode}",
                        result.StandardError));
            }
            M4bVerification verification = Probe(temporary, request.Metadata, cancellation);
            AtomicFile.Replace(temporary, request.DestinationPath);
            return verification;
        }
        finally
        {
            AtomicFile.DeleteQuietly(temporary);
            AtomicFile.DeleteQuietly(listPath);
            AtomicFile.DeleteQuietly(metadataPath);
        }
    }

    public void Dispose() => _process.Dispose();

    /// <summary>
    /// The exact FFmpeg argument vector of the remux, in order: the concat input, the ffmetadata
    /// input, the optional cover input, then the stream maps that copy the audio, take the book
    /// metadata and chapters from the ffmetadata input, and attach the cover picture.
    /// </summary>
    internal static List<string> RemuxArguments(
        M4bPackageRequest request, string listPath, string metadataPath, string destinationPath)
    {
        bool hasCover = !string.IsNullOrWhiteSpace(request.CoverImagePath);
        var arguments = new List<string>
        {
            "-hide_banner",
            "-nostdin",
            "-y",
            "-f",
            "concat",
            "-safe",
            "0",
            "-i",
            Path.GetFullPath(listPath),
            "-i",
            Path.GetFullPath(metadataPath),
        };
        if (hasCover)
        {
            arguments.Add("-i");
            arguments.Add(Path.GetFullPath(request.CoverImagePath!));
        }
        arguments.Add("-map");
        arguments.Add("0:a");
        arguments.Add("-map_metadata");
        arguments.Add("1");
        arguments.Add("-map_chapters");
        arguments.Add("1");
        if (hasCover)
        {
            arguments.Add("-map");
            arguments.Add("2:v");
            arguments.Add("-c:v");
            arguments.Add(CoverCodec(request.CoverImagePath!));
            arguments.Add("-disposition:v");
            arguments.Add("attached_pic");
        }
        arguments.Add("-c:a");
        arguments.Add("copy");
        arguments.Add("-f");
        arguments.Add("ipod");
        arguments.Add("-movflags");
        arguments.Add("+faststart");
        arguments.Add(destinationPath);
        return arguments;
    }

    private static string CoverCodec(string coverPath) =>
        string.Equals(Path.GetExtension(coverPath), ".png", StringComparison.OrdinalIgnoreCase) ? "png" : "mjpeg";

    private static void WriteConcatList(IReadOnlyList<string> partPaths, string listPath)
    {
        var text = new StringBuilder();
        foreach (string part in partPaths)
        {
            string fullPath = Path.GetFullPath(part).Replace('\\', '/');
            text.Append("file '").Append(fullPath.Replace("'", "'\\''", StringComparison.Ordinal)).Append("'\n");
        }
        File.WriteAllText(listPath, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private M4bVerification Probe(string path, M4bBookMetadata metadata, CancellationToken cancellation)
    {
        ToolRunResult result = _process.Run(
            tools.FfprobePath,
            [
                "-hide_banner",
                "-v",
                "error",
                "-show_chapters",
                "-show_entries",
                "stream=codec_name,channels,sample_rate:format=duration",
                "-of",
                "json",
                path,
            ],
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            ProbeDeadline,
            cancellation);
        if (result.ExitCode != 0)
        {
            throw new M4bPackagingException(
                ToolErrorText.Append(
                    $"FFprobe could not inspect {Path.GetFileName(path)}: exit {result.ExitCode}",
                    result.StandardError));
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
            JsonElement root = document.RootElement;
            JsonElement audio = FindAudioStream(root)
                ?? throw new M4bPackagingException("FFprobe reported no AAC stream in the packaged book.");
            string codec = ReadString(audio, "codec_name");
            int channels = ReadInt(audio, "channels");
            int sampleRate = ReadInt(audio, "sample_rate");
            if (!string.Equals(codec, "aac", StringComparison.Ordinal) || channels != 1)
            {
                throw new M4bPackagingException(
                    $"The packaged book is {codec} with {channels} channel(s); expected mono AAC.");
            }

            JsonElement format = root.TryGetProperty("format", out JsonElement formatElement)
                ? formatElement
                : throw new M4bPackagingException("FFprobe reported no container for the packaged book.");
            double duration = ReadDouble(format, "duration");
            long expectedMs = metadata.Chapters.Count == 0 ? 0 : metadata.Chapters[^1].EndMs;
            double expectedSeconds = expectedMs / 1000.0;
            if (duration <= 0 || Math.Abs(duration - expectedSeconds) > 0.5)
            {
                throw new M4bPackagingException(
                    $"The packaged book measures {duration:0.###} s but its chapters span {expectedSeconds:0.###} s.");
            }

            JsonElement[] chapters = root.TryGetProperty("chapters", out JsonElement chapterList)
                && chapterList.ValueKind == JsonValueKind.Array
                ? chapterList.EnumerateArray().ToArray()
                : [];
            if (chapters.Length != metadata.Chapters.Count)
            {
                throw new M4bPackagingException(
                    $"The packaged book carries {chapters.Length} chapter(s); expected {metadata.Chapters.Count}.");
            }
            long previousEndMs = 0;
            for (int index = 0; index < chapters.Length; index++)
            {
                JsonElement chapter = chapters[index];
                M4bChapter expected = metadata.Chapters[index];
                string title = chapter.TryGetProperty("tags", out JsonElement tags)
                    && tags.ValueKind == JsonValueKind.Object
                    ? ReadString(tags, "title")
                    : "";
                long startMs = ReadInt64(chapter, "start");
                long endMs = ReadInt64(chapter, "end");
                if (!string.Equals(title, expected.Title, StringComparison.Ordinal)
                    || startMs < previousEndMs
                    || endMs <= startMs)
                {
                    throw new M4bPackagingException(
                        $"The packaged book chapter {index + 1} is '{title}' at {startMs}..{endMs} ms; "
                        + $"expected '{expected.Title}' monotonic from {expected.StartMs} ms.");
                }
                previousEndMs = endMs;
            }
            return new M4bVerification(duration, chapters.Length, codec, sampleRate, channels);
        }
        catch (JsonException ex)
        {
            throw new M4bPackagingException("FFprobe returned malformed JSON for the packaged book.", ex);
        }
    }

    private static JsonElement? FindAudioStream(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out JsonElement streams) || streams.ValueKind != JsonValueKind.Array)
            return null;
        JsonElement? audio = null;
        foreach (JsonElement stream in streams.EnumerateArray())
        {
            if (string.Equals(ReadString(stream, "codec_name"), "aac", StringComparison.Ordinal))
                return stream;
            audio ??= stream;
        }
        return audio;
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

    private static long ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : long.TryParse(ReadString(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
                ? parsed
                : 0;

    private static double ReadDouble(JsonElement element, string name) =>
        double.TryParse(ReadString(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : 0;
}
