using StoneText.App.Speech;

namespace StoneText.App.Conversion;

/// <summary>A native output that is not the format its provider declared.</summary>
internal sealed class InvalidNativeAudioException(string message) : Exception(message);

/// <summary>
/// Strict independent validation of a provider's native MP3 output against the format the provider
/// declared. The walk mirrors the worker's own frame measurement, but is stricter: every frame must
/// be Layer III of the declared sample rate, channel count, and bitrate, the file must hold at least
/// one complete frame, and the frame chain must consume the file exactly. Trailing bytes therefore
/// mean a partial file, never acceptable audio.
/// </summary>
internal static class NativeMp3Audio
{
    public const string Container = "mp3";

    /// <summary>MPEG-1 Layer III bitrates in kbps, indexed by the header's bitrate index.</summary>
    private static readonly int[] Mpeg1Bitrates =
        [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];

    /// <summary>MPEG-2 and MPEG-2.5 Layer III bitrates in kbps, indexed by the bitrate index.</summary>
    private static readonly int[] Mpeg2Bitrates =
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];

    public static NativeAudioInfo Measure(string path, TtsAudioFormat expected) =>
        TryMeasure(path, expected, out string? reason)
        ?? throw new InvalidNativeAudioException(reason ?? $"Not a native MP3 file: {path}");

    /// <summary>Measures the file, or returns null with a reason naming the rejected frame or byte.</summary>
    public static NativeAudioInfo? TryMeasure(string path, TtsAudioFormat expected, out string? reason)
    {
        reason = null;
        if (expected.TargetBitrateBps is not { } declaredBitrate)
        {
            reason = $"The declared MP3 format '{expected.Profile}' names no target bitrate, "
                + "so a measured bitrate cannot be checked against it.";
            return null;
        }
        long total;
        try
        {
            total = new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = $"The native output could not be read: {ex.Message}";
            return null;
        }

        using FileStream stream = File.OpenRead(path);
        long offset = 0;
        int frames = 0;
        int samplesPerFrame = 0;
        var header = new byte[4];
        while (offset < total)
        {
            if (!ReadHeader(stream, header, offset))
                break;
            string? problem = DescribeFrameProblem(header, expected, declaredBitrate);
            if (problem is not null)
            {
                reason = frames == 0
                    ? $"The native output is not {expected.Profile}: {problem} at byte {offset}."
                    : $"The native output is not {expected.Profile} at frame {frames + 1} (byte {offset}): {problem}.";
                return null;
            }

            Mp3Frame frame = ReadFrame(header);
            if (offset + frame.Length > total)
            {
                reason = $"The native output has {total - offset} trailing bytes at frame {frames + 1} "
                    + $"instead of the complete {frame.Length}-byte frame.";
                return null;
            }

            frames++;
            samplesPerFrame = frame.SamplesPerFrame;
            offset += frame.Length;
        }

        if (frames == 0)
        {
            reason = "The native output holds no complete MPEG audio frame.";
            return null;
        }
        if (offset < total)
        {
            reason = $"The native output has trailing bytes after {frames} frames: {total - offset} bytes remain.";
            return null;
        }

        return new NativeAudioInfo(
            Container,
            frames * (double)samplesPerFrame / expected.SampleRateHz,
            expected.SampleRateHz,
            expected.Channels,
            declaredBitrate,
            BitsPerSample: null);
    }

    private static bool ReadHeader(FileStream stream, byte[] header, long offset)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return read == header.Length
            && header[0] == 0xFF
            && (header[1] & 0xE0) == 0xE0;
    }

    private static string? DescribeFrameProblem(
        byte[] header, TtsAudioFormat expected, int declaredBitrate)
    {
        int versionBits = header[1] >> 3 & 0x03;
        int layerBits = header[1] >> 1 & 0x03;
        int bitrateIndex = header[2] >> 4;
        int sampleRateIndex = header[2] >> 2 & 0x03;
        int modeBits = header[3] >> 6;

        if (versionBits == 0x01)
            return "the MPEG version bits are reserved";
        if (layerBits != 0x01)
            return $"the layer is not Layer III (layer bits {layerBits})";
        if (bitrateIndex is 0 or 15)
            return $"the bitrate index {bitrateIndex} is free or invalid";
        if (sampleRateIndex == 3)
            return "the sample-rate index is reserved";

        int sampleRate = SampleRates(versionBits)[sampleRateIndex];
        int bitrate = Bitrates(versionBits)[bitrateIndex] * 1000;
        if (sampleRate != expected.SampleRateHz)
            return $"the sample rate {sampleRate} Hz is not {expected.SampleRateHz} Hz";
        if (bitrate != declaredBitrate)
            return $"the bitrate {bitrate} bps is not {declaredBitrate} bps";
        bool mono = modeBits == 0x03;
        if (mono != (expected.Channels == 1))
        {
            return mono
                ? $"the channel mode is mono, but the declared format has {expected.Channels} channels"
                : $"the channel mode is not mono (mode bits {modeBits})";
        }
        return null;
    }

    private static Mp3Frame ReadFrame(byte[] header)
    {
        int versionBits = header[1] >> 3 & 0x03;
        int bitrate = Bitrates(versionBits)[header[2] >> 4] * 1000;
        int sampleRate = SampleRates(versionBits)[header[2] >> 2 & 0x03];
        int padding = header[2] >> 1 & 0x01;
        int samplesPerFrame = versionBits == 0x03 ? 1152 : 576;
        int length = (samplesPerFrame / 8 * bitrate / sampleRate) + padding;
        return new Mp3Frame(length, samplesPerFrame);
    }

    private static int[] Bitrates(int versionBits) => versionBits == 0x03 ? Mpeg1Bitrates : Mpeg2Bitrates;

    private static int[] SampleRates(int versionBits) => versionBits switch
    {
        0x03 => [44100, 48000, 32000],
        0x02 => [22050, 24000, 16000],
        _ => [11025, 12000, 8000],
    };

    private sealed record Mp3Frame(int Length, int SamplesPerFrame);
}
