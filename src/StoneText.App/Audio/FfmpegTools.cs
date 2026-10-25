using StoneText.App.Conversion;

namespace StoneText.App.Audio;

/// <summary>
/// The bundled FFmpeg/FFprobe pair the export path invokes. Both live under the application
/// folder, so a portable install needs no PATH entry, no user install, and no download; a
/// missing or unpinned tool is a visible failure before any part is encoded.
/// </summary>
internal sealed record FfmpegTools(string FfmpegPath, string FfprobePath)
{
    /// <summary>The bundle-relative directory the build stages the two static binaries into.</summary>
    public const string RelativeDirectory = "runtime/ffmpeg";

    public const string FfmpegName = "ffmpeg.exe";

    public const string FfprobeName = "ffprobe.exe";

    public static FfmpegTools Resolve(string appDirectory) =>
        ResolveFrom(Path.Combine(appDirectory, RelativeDirectory.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Resolves the pair from one directory; each missing binary is named in the failure.</summary>
    public static FfmpegTools ResolveFrom(string directory)
    {
        string ffmpegPath = Path.Combine(directory, FfmpegName);
        string ffprobePath = Path.Combine(directory, FfprobeName);
        var missing = new List<string>();
        if (!File.Exists(ffmpegPath))
            missing.Add(ffmpegPath);
        if (!File.Exists(ffprobePath))
            missing.Add(ffprobePath);
        if (missing.Count > 0)
        {
            throw new FfmpegUnavailableException(
                "The bundled FFmpeg tools are missing: " + string.Join(", ", missing)
                + ". Reinstall the application folder with its runtime/ffmpeg pair.");
        }
        return new FfmpegTools(ffmpegPath, ffprobePath);
    }
}

/// <summary>A missing or unreadable bundled tool; the export phase turns it into a visible failure.</summary>
internal sealed class FfmpegUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>One encode/probe problem that is not a cancellation: the part failed for a named reason.</summary>
internal sealed class OpusEncodingException(string message, Exception? innerException = null)
    : Exception(message, innerException);
