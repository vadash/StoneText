using System.Globalization;
using StoneText.App.Conversion;

namespace StoneText.App.Audio;

/// <summary>
/// One native chunk decoded into the samples the pop gate scans: mono 16-bit PCM at one fixed
/// rate. The detector measures its windows in seconds, so a fixed decode rate compares every
/// provider's container the same way.
/// </summary>
internal sealed record DecodedSamples(short[] Samples, int SampleRateHz)
{
    public const int SampleRate = 48000;

    public const int Channels = 1;
}

/// <summary>One native chunk that could not be decoded; the message names the file.</summary>
internal sealed class SampleDecodingException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// The sample decode seam the commit gate's pop check reads: one native file in, one in-memory
/// PCM buffer out. The production binding is <see cref="BundledSampleDecoder"/>; the conversion
/// tests bind a fake so no process starts. This is test-seam design, not product abstraction.
/// </summary>
internal interface ISampleDecoder
{
    /// <summary>
    /// Decodes <paramref name="path"/> to mono samples. A cancellation propagates unchanged, and
    /// a file that cannot be decoded is a <see cref="SampleDecodingException"/>; a runner failure
    /// before the child starts (a missing executable) keeps the runner's own exception.
    /// </summary>
    DecodedSamples Decode(string path, CancellationToken cancellation);
}

/// <summary>
/// Decodes any native container the providers write (MP3, WAV, later Ogg) into
/// <see cref="DecodedSamples"/>. A mono 16-bit PCM WAV decodes directly from the file at its
/// own sample rate, keeping sample values exact and spawning no process; any other shape falls
/// through to the bundled FFmpeg, which detects the container from the bytes. One decode per
/// call, so the decoder holds no process and needs no disposal; the caller owns the cancellation
/// and a deadline bounds the child.
/// </summary>
internal sealed class BundledSampleDecoder(FfmpegTools tools) : ISampleDecoder
{
    /// <summary>One chunk is small work; a runaway child is killed and named.</summary>
    public static readonly TimeSpan DecodeDeadline = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Decodes <paramref name="path"/> to raw little-endian PCM on stdout. A cancellation
    /// propagates unchanged; a decode that fails is a <see cref="SampleDecodingException"/>.
    /// </summary>
    public DecodedSamples Decode(string path, CancellationToken cancellation)
    {
        if (!File.Exists(path))
            throw new SampleDecodingException($"The native audio to inspect is missing: {path}.");

        string fullPath = Path.GetFullPath(path);
        if (NativeWavAudio.TryDecodeMonoPcm16(fullPath) is { } direct)
            return direct;
        string fileName = Path.GetFileName(fullPath);
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-i", fullPath,
            "-f", "s16le",
            "-ac", DecodedSamples.Channels.ToString(CultureInfo.InvariantCulture),
            "-ar", DecodedSamples.SampleRate.ToString(CultureInfo.InvariantCulture),
            "-",
        ];
        using var process = new ToolProcess();
        ToolBytesResult result = process.RunBinary(
            tools.FfmpegPath, arguments, Path.GetDirectoryName(fullPath)!, DecodeDeadline, cancellation);
        if (result.ExitCode != 0)
        {
            throw new SampleDecodingException(
                ToolErrorText.Append($"FFmpeg could not decode {fileName}: exit {result.ExitCode}", result.StandardError));
        }
        if (result.StandardOutput.Length < DecodedSamples.Channels * sizeof(short))
            throw new SampleDecodingException($"FFmpeg decoded no audio from {fileName}");
        // The child writes little-endian frames, which is the byte order of a 16-bit value here.
        short[] samples = new short[result.StandardOutput.Length / sizeof(short)];
        Buffer.BlockCopy(result.StandardOutput, 0, samples, 0, samples.Length * sizeof(short));
        return new DecodedSamples(samples, DecodedSamples.SampleRate);
    }
}
