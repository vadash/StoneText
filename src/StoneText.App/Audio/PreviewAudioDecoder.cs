using System.Globalization;

namespace StoneText.App.Audio;

/// <summary>
/// One preview sentence decoded into the single buffer the wave-output device writes: mono 24 kHz
/// 16-bit PCM, which is the format both providers record and the export uses internally. FFmpeg
/// detects the container from the bytes, so no code path here branches on the file extension. A
/// whole preview sentence is a few hundred kilobytes, so the buffer is held in memory.
/// </summary>
internal sealed record DecodedPreviewAudio(byte[] Pcm)
{
    public const int SampleRateHz = 24000;

    public const int Channels = 1;

    public const short BitsPerSample = 16;

    public const int BytesPerSecond = SampleRateHz * Channels * (BitsPerSample / 8);

    public TimeSpan Duration => TimeSpan.FromTicks(Pcm.LongLength * TimeSpan.TicksPerSecond / BytesPerSecond);
}

/// <summary>One preview that could not be decoded; the message names the file the user asked for.</summary>
internal sealed class PreviewDecodingException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// The preview decode seam the player drives: one file in, one in-memory PCM buffer out. The
/// production binding is <see cref="BundledPreviewAudioDecoder"/>; the player tests bind a fake
/// so no process starts. This is test-seam design, not product abstraction.
/// </summary>
internal interface IPreviewAudioDecoder
{
    /// <summary>
    /// Decodes <paramref name="path"/> to the buffer the wave-output device writes. A
    /// cancellation propagates unchanged; every other failure is a
    /// <see cref="PreviewDecodingException"/>.
    /// </summary>
    DecodedPreviewAudio Decode(string path, CancellationToken cancellation);
}

/// <summary>
/// Decodes any audio container the providers write (MP3, WAV, later Ogg) through the bundled
/// FFmpeg into <see cref="DecodedPreviewAudio"/>. One decode per call, so the decoder holds no
/// process and needs no disposal; the caller owns the cancellation and a deadline bounds the child.
/// </summary>
internal sealed class BundledPreviewAudioDecoder(FfmpegTools tools) : IPreviewAudioDecoder
{
    /// <summary>One preview sentence is small work; a runaway child is killed and named.</summary>
    public static readonly TimeSpan DecodeDeadline = TimeSpan.FromMinutes(2);

    private const int ErrorTailLength = 600;

    /// <summary>
    /// Decodes <paramref name="path"/> to raw little-endian PCM on stdout. A cancellation
    /// propagates unchanged; every other failure is a <see cref="PreviewDecodingException"/>.
    /// </summary>
    public DecodedPreviewAudio Decode(string path, CancellationToken cancellation)
    {
        if (!File.Exists(path))
            throw new PreviewDecodingException($"The preview file is missing: {path}.");

        string fullPath = Path.GetFullPath(path);
        string fileName = Path.GetFileName(fullPath);
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-i", fullPath,
            "-f", "s16le",
            "-ac", DecodedPreviewAudio.Channels.ToString(CultureInfo.InvariantCulture),
            "-ar", DecodedPreviewAudio.SampleRateHz.ToString(CultureInfo.InvariantCulture),
            "-",
        ];
        using var process = new ToolProcess();
        ToolBytesResult result = process.RunBinary(
            tools.FfmpegPath, arguments, Path.GetDirectoryName(fullPath)!, DecodeDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new PreviewDecodingException(
                $"FFmpeg could not decode {fileName}: exit {result.ExitCode}"
                + (result.StandardError.Length == 0 ? "." : " — " + Tail(result.StandardError)));
        }
        if (result.StandardOutput.Length < DecodedPreviewAudio.Channels * (DecodedPreviewAudio.BitsPerSample / 8))
            throw new PreviewDecodingException($"FFmpeg decoded no audio from {fileName}.");
        return new DecodedPreviewAudio(result.StandardOutput);
    }

    private static string Tail(string value) =>
        value.Length <= ErrorTailLength ? value : value[^ErrorTailLength..];
}
