using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Serilog;
using StoneText.App.Audio;
using StoneText.App.Conversion;

namespace StoneText.App.Voice;

/// <summary>
/// Writes one custom voice package: each kept clip assembled from its piece spans, matched to the
/// golden clip's loudness, plus the descriptive metadata. Assembly cuts every piece from the
/// merged source with bundled FFmpeg, trims the cut edges' quiet at -40 dBFS, and joins the pieces
/// in timeline order with exactly 300 ms of digital silence per join, so a seam never stacks the
/// join on top of the piece's own near-silence. Loudness is gain-only: one scan of the assembled
/// golden clip freezes the target, and each assembled clip gets an in-graph two-pass loudnorm to
/// those values with the vocal-band cleanup and the mono 24 kHz resample. No EQ match, de-reverb,
/// denoise, or wrapper package runs. The runner is the production process boundary: production
/// binds the bundled ToolProcess habit, tests bind a recorder, and tools resolve through the
/// bundled pair. After each clip encodes, the file is rewritten in place so both edges hold the
/// fixed silence, and the recorded duration is read back from that file.
/// </summary>
internal sealed class BundledVoicePackageWriter(
    FfmpegTools tools,
    Func<string, IReadOnlyList<string>, string, TimeSpan, CancellationToken, ToolRunResult>? run = null)
{
    private static readonly ILogger Log = Serilog.Log.ForContext<BundledVoicePackageWriter>();

    public static readonly TimeSpan MeasureDeadline = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan EncodeDeadline = TimeSpan.FromMinutes(30);

    public VoicePackageSaveResult Save(VoicePackageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourcePath) || !File.Exists(request.SourcePath))
            throw new VoicePackageSaveException(
                $"The chapter audio is missing: {request.SourcePath ?? ""}. Hold the source file and save again.");
        VoicePackageClip? golden = request.KeptClips.FirstOrDefault(clip => clip.IsGolden);
        if (golden is null)
            throw new VoicePackageSaveException("Star one golden clip before saving; the pool matches its loudness.");
        if (request.KeptClips.Count == 0)
            throw new VoicePackageSaveException("Keep at least one clip before saving.");
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new VoicePackageSaveException("Name the voice before saving.");
        foreach (VoicePackageClip clip in request.KeptClips)
        {
            if (clip.Pieces is not { Count: > 0 })
                throw new VoicePackageSaveException(
                    $"The clip at {clip.Start:0.0} s has no pieces to assemble; review the source again.");
        }
        EnsureToolsReadable();

        string folderName = string.IsNullOrWhiteSpace(request.PackageId) ? ToSlug(request.Name) : request.PackageId;
        if (!string.Equals(Path.GetFileName(folderName), folderName, StringComparison.Ordinal)
            || folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || folderName.Contains(':'))
            throw new VoicePackageSaveException($"The saved voice folder name is unusable: {folderName}.");
        string packageDirectory = Path.Combine(request.DestinationRoot, folderName);
        string staging = UniqueSiblingPath(request.DestinationRoot, folderName, "staging");
        try
        {
            Directory.CreateDirectory(staging);
            cancellation.ThrowIfCancellationRequested();
            LoudnessTarget? target = MeasureGolden(golden, request, staging, cancellation);
            List<VoicePackageClip> ordered = request.KeptClips.OrderBy(clip => clip.Index).ToList();
            foreach (VoicePackageClip clip in ordered)
            {
                cancellation.ThrowIfCancellationRequested();
                string fileName = $"clip-{clip.Index:D6}.wav";
                string destination = Path.Combine(staging, fileName);
                string assembled = Path.Combine(staging, $"assembly-{clip.Index:D6}.wav");
                LoudnessMeasurement? measured;
                try
                {
                    AssembleClip(clip, request, assembled, cancellation);
                    measured = MeasureClip(assembled, clip, request, cancellation);
                    EncodeKeptClip(clip, assembled, target, measured, destination, cancellation);
                }
                finally
                {
                    TryDelete(assembled);
                }
                NormalizeClipEdges(destination, clip.Duration);
                File.WriteAllText(Path.Combine(staging, $"clip-{clip.Index:D6}.txt"), clip.Transcript);
            }
            var metadata = new VoicePackageMetadata(
                SchemaVersion: 2,
                Provider: request.Provider,
                Name: request.Name,
                Gender: request.Gender,
                Accent: request.Accent,
                Note: request.Note ?? "",
                AccentCode: request.AccentCode,
                GoldenClip: $"clip-{golden.Index:D6}.wav");
            File.WriteAllBytes(Path.Combine(staging, "voice.json"), VoicePackageMetadataJson.Serialize(metadata));
            cancellation.ThrowIfCancellationRequested();
            CommitStaging(staging, packageDirectory, request.DestinationRoot, folderName);
            string metadataPath = Path.Combine(packageDirectory, "voice.json");
            var clipFiles = ordered
                .Select(clip => Path.Combine(packageDirectory, $"clip-{clip.Index:D6}.wav"))
                .ToList();
            string? warning = target is null
                ? "The golden clip's loudness could not be measured, so this voice was saved without loudness normalization and clip loudness may vary."
                : null;
            return new VoicePackageSaveResult(packageDirectory, metadataPath, clipFiles, request.Provider, null, warning);

        }
        catch (VoicePackageSaveException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw new VoicePackageSaveException($"The voice could not be saved: {failure.Message}", failure);
        }
        finally
        {
            if (Directory.Exists(staging))
                TryDeleteDirectory(staging);
        }
    }

    private static string UniqueSiblingPath(string destinationRoot, string folderName, string kind) =>
        Path.Combine(destinationRoot, $".{folderName}.{kind}-{Guid.NewGuid():N}");

    private static void CommitStaging(string staging, string packageDirectory, string destinationRoot, string folderName)
    {
        string? backup = null;
        if (Directory.Exists(packageDirectory))
        {
            backup = UniqueSiblingPath(destinationRoot, folderName, "backup");
            Directory.Move(packageDirectory, backup);
        }
        try
        {
            Directory.Move(staging, packageDirectory);
        }
        catch
        {
            TryDeleteDirectory(staging);
            if (backup is not null)
            {
                try
                {
                    Directory.Move(backup, packageDirectory);
                }
                catch (Exception restoreFailure) when (restoreFailure is IOException or UnauthorizedAccessException)
                {
                    Log.Error(
                        restoreFailure,
                        "The previous voice package {Backup} could not be restored to {Package}: {Reason}",
                        Path.GetFileName(backup),
                        packageDirectory,
                        restoreFailure.Message);
                }
            }
            throw;
        }
        if (backup is not null)
            TryDeleteDirectory(backup);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Log.Warning(
                "The temporary voice folder {Directory} could not be deleted: {Reason}",
                Path.GetFileName(path),
                failure.Message);
        }
    }

    /// <summary>
    /// The folder slug is derived from the name once, so renaming keeps the folder while the
    /// saved audio changes the content, never the identity.
    /// </summary>
    internal static string ToSlug(string name)
    {
        string lowered = (name ?? "").Trim().ToLowerInvariant();
        char[] letters = lowered.Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray();
        string slug = new string(letters).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        if (slug.Length == 0)
            slug = "voice";
        if (slug.Length > 80)
            slug = slug[..80].TrimEnd('-');
        if (slug.Length == 0)
            slug = "voice";
        if (IsReservedDevice(slug))
            slug = "voice-" + slug;
        return slug;
    }

    private static bool IsReservedDevice(string slug)
    {
        string upper = slug.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL")
            return true;
        return (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
            && upper.Length == 4 && upper[3] is >= '0' and <= '9';
    }

    private void EnsureToolsReadable()
    {
        var missing = new List<string>();
        if (!File.Exists(tools.FfmpegPath))
            missing.Add(tools.FfmpegPath);
        if (!File.Exists(tools.FfprobePath))
            missing.Add(tools.FfprobePath);
        if (missing.Count > 0)
        {
            throw new VoicePackageSaveException(
                "The bundled FFmpeg tools are missing: " + string.Join(", ", missing)
                + ". Reinstall the application folder with its runtime/ffmpeg pair.");
        }
    }

    private LoudnessTarget? MeasureGolden(
        VoicePackageClip golden,
        VoicePackageRequest request,
        string packageDirectory,
        CancellationToken cancellation)
    {
        string assembled = Path.Combine(packageDirectory, "assembly-golden.wav");
        LoudnessMeasurement? measured;
        try
        {
            AssembleClip(golden, request, assembled, cancellation);
            measured = MeasureClip(assembled, golden, request, cancellation);
        }
        finally
        {
            TryDelete(assembled);
        }
        return measured is null
            ? null
            : new LoudnessTarget(
                Clamp(measured.Integrated, -70, -5),
                Clamp(measured.TruePeak, -9, 0),
                Clamp(measured.Range, 1, 50));
    }

    /// <summary>
    /// loudnorm refuses a target outside its own parameter ranges (I -70..-5, TP -9..0, LRA 1..50),
    /// so a very quiet or very steady golden clip is clamped to the nearest accepted target rather
    /// than failing the whole save.
    /// </summary>
    private static string Clamp(string value, double minimum, double maximum) =>
        Math.Clamp(double.Parse(value, CultureInfo.InvariantCulture), minimum, maximum)
            .ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>
    /// Cuts each piece span from the merged source, trims quiet at the cut edges at the -40 dBFS
    /// peak threshold, and joins the pieces in the list's timeline order with exactly 300 ms of
    /// digital silence between neighbours plus a 300 ms lead-in and lead-out, so every file
    /// starts and ends on the same silence. Trimming before the timestamp reset keeps each seam
    /// at exactly 300 ms. The assembled file is mono 24 kHz 16-bit PCM, the shape the loudness
    /// scan and the encoder read.
    /// </summary>
    private void AssembleClip(
        VoicePackageClip clip,
        VoicePackageRequest request,
        string destination,
        CancellationToken cancellation)
    {
        IReadOnlyList<VoicePiece> pieces = clip.Pieces!;
        var graph = new StringBuilder();
        for (int index = 0; index < pieces.Count; index++)
        {
            VoicePiece piece = pieces[index];
            double start = Math.Max(0, piece.Start);
            double end = Math.Max(start, piece.End);
            graph.Append($"[0:a]atrim=start={FormatSeconds(start)}:end={FormatSeconds(end)},")
                .Append("silenceremove=detection=peak:start_periods=1:start_threshold=-40dB,")
                .Append("asetpts=PTS-STARTPTS,aformat=sample_fmts=s16:sample_rates=24000:channel_layouts=mono,")
                // silenceremove's stop_periods truncates at the first silence period, which would
                // drop every word after an interior pause; reversing trims only the trailing edge.
                .Append("areverse,silenceremove=detection=peak:start_periods=1:start_threshold=-40dB,areverse")
                .Append($"[p{index}];");
        }
        for (int join = 0; join <= pieces.Count; join++)
        {
            graph.Append("anullsrc=r=24000:cl=mono,atrim=start=0:end=0.3,asetpts=PTS-STARTPTS,")
                .Append("aformat=sample_fmts=s16:sample_rates=24000:channel_layouts=mono")
                .Append($"[j{join}];");
        }
        var labels = new StringBuilder();
        for (int index = 0; index < pieces.Count; index++)
        {
            labels.Append($"[j{index}]");
            labels.Append($"[p{index}]");
        }
        labels.Append($"[j{pieces.Count}]");
        graph.Append(labels).Append($"concat=n={2 * pieces.Count + 1}:v=0:a=1[out]");
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-i", Path.GetFullPath(request.SourcePath),
            "-filter_complex", graph.ToString(),
            "-map", "[out]",
            "-ac", "1",
            "-ar", "24000",
            "-c:a", "pcm_s16le",
            "-y",
            destination,
        ];
        ToolRunResult result = Run(
            tools.FfmpegPath, arguments, Path.GetDirectoryName(destination)!, MeasureDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new VoicePackageSaveException(
                ToolErrorText.Append($"The clip at {clip.Start:0.0} s could not be assembled", result.StandardError));
        }
    }

    private static string FormatSeconds(double seconds) =>
        seconds.ToString("0.######", CultureInfo.InvariantCulture);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Log.Warning("The assembled clip {File} could not be deleted: {Reason}", Path.GetFileName(path), failure.Message);
        }
    }

    private LoudnessMeasurement? MeasureClip(
        string assembled, VoicePackageClip clip, VoicePackageRequest request, CancellationToken cancellation)
    {
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-nostats",
            // loudnorm writes its JSON summary at INFO, so -v error would capture an empty scan.
            "-v", "info",
            "-i", assembled,
            "-af", "ebur128=peak=true:framelog=quiet,loudnorm=print_format=json",
            "-f", "null",
            "-",
        ];
        ToolRunResult result = Run(tools.FfmpegPath, arguments, request.DestinationRoot, MeasureDeadline, cancellation);
        if (result.ExitCode == 0 && TryReadMeasurement(result.StandardError, out LoudnessMeasurement? measured))
            return measured;

        string reason = result.ExitCode == 0
            ? "the scan produced no readable loudnorm measurement"
            : $"FFmpeg exited with code {result.ExitCode}: {ToolErrorText.Tail(result.StandardError)}";
        Log.Warning(
            "The loudness scan for the clip at {Start:0.0} s was unusable; the voice is saved without loudness normalization: {Reason}",
            clip.Start,
            reason);
        return null;
    }

    /// <summary>
    /// loudnorm prints its JSON summary to stderr among FFmpeg's own INFO lines, so the object is
    /// located by its first key and parsed on its own; a scan with no object, or one whose values
    /// are not finite numbers, is unusable.
    /// </summary>
    private static bool TryReadMeasurement(string standardError, out LoudnessMeasurement? measurement)
    {
        measurement = null;
        int key = standardError.IndexOf("\"input_i\"", StringComparison.Ordinal);
        if (key < 0)
            return false;
        int open = standardError.LastIndexOf('{', key);
        int close = standardError.IndexOf('}', key);
        if (open < 0 || close < open)
            return false;
        try
        {
            using JsonDocument document = JsonDocument.Parse(standardError[open..(close + 1)]);
            JsonElement root = document.RootElement;
            var candidate = new LoudnessMeasurement(
                ReadNumber(root, "input_i"),
                ReadNumber(root, "input_tp"),
                ReadNumber(root, "input_lra"),
                ReadNumber(root, "input_thresh"));
            if (!IsFiniteNumber(candidate.Integrated)
                || !IsFiniteNumber(candidate.TruePeak)
                || !IsFiniteNumber(candidate.Range)
                || !IsFiniteNumber(candidate.Threshold))
            {
                return false;
            }
            measurement = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsFiniteNumber(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
        && double.IsFinite(parsed);

    private void EncodeKeptClip(
        VoicePackageClip clip,
        string assembled,
        LoudnessTarget? target,
        LoudnessMeasurement? measured,
        string destination,
        CancellationToken cancellation)
    {
        string graph = "highpass=f=80,lowpass=f=10000,";
        if (target is not null && measured is not null)
        {
            graph +=
                $"loudnorm=I={target.Integrated}:TP={target.TruePeak}:LRA={target.Range}"
                + $":measured_I={measured.Integrated}:measured_TP={measured.TruePeak}"
                + $":measured_LRA={measured.Range}:measured_thresh={measured.Threshold}:linear=true,";
        }
        graph += "aresample=24000,aformat=sample_fmts=s16:channel_layouts=mono";
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-i", assembled,
            "-af", graph,
            "-c:a", "pcm_s16le",
            "-ac", "1",
            "-ar", "24000",
            "-y",
            destination,
        ];
        ToolRunResult result = Run(
            tools.FfmpegPath, arguments, Path.GetDirectoryName(destination)!, EncodeDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new VoicePackageSaveException(
                ToolErrorText.Append($"The clip at {clip.Start:0.0} s could not be saved", result.StandardError));
        }
    }

    /// <summary>
    /// Rewrites one encoded clip so both edges hold the fixed silence, and returns the duration
    /// the resulting file measures, rounded to milliseconds. A clip whose bytes are not mono
    /// 16-bit PCM, or which the edge module leaves alone, is saved as encoded with a logged
    /// warning; the save never fails on it.
    /// </summary>
    private static double NormalizeClipEdges(string path, double fallbackSeconds)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string fileName = Path.GetFileName(path);
        if (!TryReadWav(bytes, out WavPcm? wav, out string? reason))
        {
            Log.Warning(
                "The clip {File} keeps its encoded edges because its WAV header is unusable: {Reason}",
                fileName,
                reason);
            return Math.Round(fallbackSeconds, 3);
        }
        if (!wav.IsMono16Pcm)
        {
            Log.Warning(
                "The clip {File} keeps its encoded edges because it is not mono 16-bit PCM: {Shape}",
                fileName,
                wav.Shape);
            return Math.Round(wav.DurationSeconds ?? fallbackSeconds, 3);
        }
        ClipEdgeSilenceResult result = ClipEdgeSilence.Normalize(wav.Samples, wav.SampleRateHz);
        if (result.Skipped)
        {
            Log.Warning(
                "The clip {File} keeps its encoded edges because the edge step skipped it: {Reason}",
                fileName,
                result.SkipReason);
            return Math.Round(wav.DurationSeconds ?? fallbackSeconds, 3);
        }
        File.WriteAllBytes(path, RewriteWav(wav.FormatChunk, result.Samples));
        return Math.Round(result.Samples.Length / (double)wav.SampleRateHz, 3);
    }

    /// <summary>
    /// Reads the first PCM format chunk and the data chunk of a RIFF/WAVE file. A header that
    /// does not describe a whole 16-bit sample stream is rejected with a reason; a readable
    /// header of another shape is returned so the caller can still state its duration.
    /// </summary>
    private static bool TryReadWav(byte[] bytes, [NotNullWhen(true)] out WavPcm? wav, out string? reason)
    {
        wav = null;
        reason = null;
        if (bytes.Length < 12
            || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            reason = "it is not a RIFF/WAVE file";
            return false;
        }
        long end = Math.Min(ReadUInt32(bytes, 4) + 8L, bytes.Length);
        int offset = 12;
        byte[]? formatChunk = null;
        int audioFormat = 0;
        int channels = 0;
        int sampleRate = 0;
        long byteRate = 0;
        int blockAlign = 0;
        int bits = 0;
        while (offset + 8 <= end)
        {
            long size = ReadUInt32(bytes, offset + 4);
            int payload = offset + 8;
            if (payload + size > end)
            {
                reason = "a chunk declares more bytes than the file holds";
                return false;
            }
            if (bytes.AsSpan(offset, 4).SequenceEqual("fmt "u8) && size >= 16)
            {
                audioFormat = ReadUInt16(bytes, payload);
                channels = ReadUInt16(bytes, payload + 2);
                sampleRate = (int)ReadUInt32(bytes, payload + 4);
                byteRate = ReadUInt32(bytes, payload + 8);
                blockAlign = ReadUInt16(bytes, payload + 12);
                bits = ReadUInt16(bytes, payload + 14);
                formatChunk = bytes[(int)payload..(int)(payload + size)];
            }
            else if (bytes.AsSpan(offset, 4).SequenceEqual("data"u8) && formatChunk is not null)
            {
                string shape = $"audio format {audioFormat}, {channels} channel(s), {bits}-bit";
                if (audioFormat != 1 || channels != 1 || bits != 16)
                {
                    wav = new WavPcm(sampleRate, byteRate, size, formatChunk, [], IsMono16Pcm: false, shape);
                    return true;
                }
                if (sampleRate <= 0 || size % 2 != 0 || blockAlign != 2 || byteRate != sampleRate * 2L)
                {
                    reason = "its PCM fields disagree: " + shape;
                    return false;
                }
                short[] samples = new short[size / 2];
                for (int index = 0; index < samples.Length; index++)
                    samples[index] = (short)ReadUInt16(bytes, payload + index * 2);
                wav = new WavPcm(sampleRate, byteRate, size, formatChunk, samples, IsMono16Pcm: true, shape);
                return true;
            }
            offset = payload + (int)size + ((int)size & 1);
        }
        reason = "it holds no usable 'fmt ' and 'data' pair";
        return false;
    }

    /// <summary>
    /// Rebuilds the WAV around the rewritten samples: the original <c>fmt </c> payload verbatim
    /// plus one <c>data</c> chunk. The encoder's metadata chunks are dropped because the pool
    /// clip carries only its audio.
    /// </summary>
    private static byte[] RewriteWav(byte[] formatChunk, short[] samples)
    {
        int dataSize = samples.Length * 2;
        int padding = formatChunk.Length & 1;
        int riffSize = 4 + 8 + formatChunk.Length + padding + 8 + dataSize;
        byte[] pcm = new byte[dataSize];
        for (int index = 0; index < samples.Length; index++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * 2, 2), samples[index]);
        using var stream = new MemoryStream(8 + riffSize);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)riffSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write((uint)formatChunk.Length);
        writer.Write(formatChunk);
        if (padding != 0)
            writer.Write((byte)0);
        writer.Write("data"u8);
        writer.Write((uint)dataSize);
        writer.Write(pcm);
        writer.Flush();
        return stream.ToArray();
    }

    private static int ReadUInt16(byte[] bytes, int offset) => bytes[offset] | (bytes[offset + 1] << 8);

    private static long ReadUInt32(byte[] bytes, int offset) =>
        bytes[offset] | ((long)bytes[offset + 1] << 8) | ((long)bytes[offset + 2] << 16)
        | ((long)bytes[offset + 3] << 24);

    private static string ReadNumber(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            ? value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : value.ToString()
            : "";

    private ToolRunResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        CancellationToken cancellation)
    {
        if (run is not null)
            return run(executable, arguments, workingDirectory, deadline, cancellation);
        using var process = new ToolProcess();
        return process.Run(executable, arguments, workingDirectory, deadline, cancellation);
    }

    private sealed record LoudnessTarget(string Integrated, string TruePeak, string Range);

    private sealed record LoudnessMeasurement(string Integrated, string TruePeak, string Range, string Threshold);

    private sealed record WavPcm(
        int SampleRateHz,
        long ByteRate,
        long DataSize,
        byte[] FormatChunk,
        short[] Samples,
        bool IsMono16Pcm,
        string Shape)
    {
        public double? DurationSeconds => ByteRate > 0 ? DataSize / (double)ByteRate : null;
    }
}
