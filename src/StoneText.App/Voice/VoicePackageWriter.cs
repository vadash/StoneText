using System.Globalization;
using System.Text.Json;
using Serilog;
using StoneText.App.Audio;
using StoneText.App.Conversion;

namespace StoneText.App.Voice;

/// <summary>
/// Writes one custom voice package: the kept pool clips matched to the golden clip's loudness
/// plus the descriptive metadata. Loudness is gain-only: one scan of the golden clip freezes
/// the target, and each kept clip gets an in-graph two-pass loudnorm to those values with the
/// vocal-band cleanup and the mono 24 kHz resample. No EQ match, de-reverb, denoise, or wrapper
/// package runs; the only filters on any graph are loudnorm, highpass, lowpass, aresample,
/// aformat, and ebur128. The runner is the production process boundary: production binds the
/// bundled ToolProcess habit, tests bind a recorder, and tools resolve through the bundled pair.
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
        EnsureToolsReadable();

        string slug = string.IsNullOrWhiteSpace(request.PackageId) ? ToSlug(request.Name) : ToSlug(request.PackageId);
        string packageDirectory = Path.Combine(request.DestinationRoot, slug);
        try
        {
            Directory.CreateDirectory(packageDirectory);
            LoudnessTarget? target = MeasureGolden(golden, request, cancellation);
            List<VoicePackageClip> ordered = request.KeptClips.OrderBy(clip => clip.Index).ToList();
            var clipFiles = new List<string>(ordered.Count);
            var metadataClips = new List<VoicePackageClipMetadata>(ordered.Count);
            foreach (VoicePackageClip clip in ordered)
            {
                string fileName = $"clip-{clip.Index:D6}.wav";
                string destination = Path.Combine(packageDirectory, fileName);
                LoudnessMeasurement? measured = MeasureClip(clip, request, cancellation);
                EncodeKeptClip(clip, target, measured, request, destination, cancellation);
                File.WriteAllText(Path.Combine(packageDirectory, $"clip-{clip.Index:D6}.txt"), clip.Transcript);
                clipFiles.Add(destination);
                metadataClips.Add(new VoicePackageClipMetadata(
                    clip.Index, clip.Start, clip.Duration, clip.Transcript, clip.IsGolden, fileName));
            }
            PruneStaleClips(packageDirectory, ordered);
            var metadata = new VoicePackageMetadata(
                SchemaVersion: 1,
                Id: slug,
                Provider: request.Provider,
                Name: request.Name,
                Gender: request.Gender,
                Accent: request.Accent,
                Note: request.Note ?? "",
                BuiltIn: false,
                Clips: metadataClips);
            byte[] payload = ConversionJson.SerializeToUtf8(metadata);
            string metadataPath = Path.Combine(packageDirectory, "voice.json");
            string staging = metadataPath + ".tmp";
            File.WriteAllBytes(staging, payload);
            File.Move(staging, metadataPath, overwrite: true);
            return new VoicePackageSaveResult(packageDirectory, metadataPath, clipFiles);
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

    private LoudnessTarget? MeasureGolden(VoicePackageClip golden, VoicePackageRequest request, CancellationToken cancellation)
    {
        LoudnessMeasurement? measured = MeasureClip(golden, request, cancellation);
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

    private LoudnessMeasurement? MeasureClip(
        VoicePackageClip clip, VoicePackageRequest request, CancellationToken cancellation)
    {
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-nostats",
            // loudnorm writes its JSON summary at INFO, so -v error would capture an empty scan.
            "-v", "info",
            "-ss", clip.Start.ToString(CultureInfo.InvariantCulture),
            "-t", clip.Duration.ToString(CultureInfo.InvariantCulture),
            "-i", Path.GetFullPath(request.SourcePath),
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
        Log.Error(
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
        LoudnessTarget? target,
        LoudnessMeasurement? measured,
        VoicePackageRequest request,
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
            "-ss", clip.Start.ToString(CultureInfo.InvariantCulture),
            "-t", clip.Duration.ToString(CultureInfo.InvariantCulture),
            "-i", Path.GetFullPath(request.SourcePath),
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

    private static void PruneStaleClips(string packageDirectory, IReadOnlyList<VoicePackageClip> kept)
    {
        var live = new HashSet<string>(kept.Select(clip => $"clip-{clip.Index:D6}"), StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(packageDirectory, "clip-*.wav"))
        {
            if (!live.Contains(Path.GetFileNameWithoutExtension(path)))
                File.Delete(path);
        }
        foreach (string path in Directory.EnumerateFiles(packageDirectory, "clip-*.txt"))
        {
            if (!live.Contains(Path.GetFileNameWithoutExtension(path)))
                File.Delete(path);
        }
    }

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
}
