namespace StoneText.App.Conversion;

/// <summary>The measured shape of one native MP3 output.</summary>
internal sealed record NativeMp3Info(int Frames, double DurationSeconds, int SampleRateHz, int Channels, int BitrateBps);

/// <summary>A native output that is not the committed audio profile.</summary>
internal sealed class InvalidNativeAudioException(string message) : Exception(message);

/// <summary>
/// Strict independent validation of a provider's native MP3 output. The walk mirrors the worker's
/// own frame measurement, but is stricter: every frame must be the pinned MPEG-2 Layer III
/// 24 kHz mono 96 kbps profile, the file must hold at least one complete frame, and the frame
/// chain must consume the file exactly. Trailing bytes therefore mean a partial file, never
/// acceptable audio.
/// </summary>
internal static class NativeMp3Audio
{
    private static readonly int[] Mpeg2Bitrates =
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];

    private static readonly int[] SampleRatesMpeg2 = [22050, 24000, 16000, 0];

    public const int RequiredSampleRateHz = 24000;

    public const int RequiredBitrateBps = 96000;

    public const int RequiredChannels = 1;

    private const int RequiredSamplesPerFrame = 576;

    public static NativeMp3Info Measure(string path) =>
        TryMeasure(path, out string? reason)
        ?? throw new InvalidNativeAudioException(reason ?? $"Not a native MP3 file: {path}");

    /// <summary>Measures the file, or returns null with a reason naming the rejected frame or byte.</summary>
    public static NativeMp3Info? TryMeasure(string path, out string? reason)
    {
        reason = null;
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
        var header = new byte[4];
        while (offset < total)
        {
            if (!ReadHeader(stream, header, offset))
                break;
            string? problem = DescribeFrameProblem(header);
            if (problem is not null)
            {
                reason = frames == 0
                    ? $"The native output is not {FormatSummary()}: {problem} at byte {offset}."
                    : $"The native output is not {FormatSummary()} at frame {frames + 1} (byte {offset}): {problem}.";
                return null;
            }

            int sampleRate = SampleRatesMpeg2[header[2] >> 2 & 0x03];
            int bitrate = Mpeg2Bitrates[header[2] >> 4];
            int padding = header[2] >> 1 & 0x01;
            int frameLength = RequiredSamplesPerFrame / 8 * bitrate * 1000 / sampleRate + padding;
            if (offset + frameLength > total)
            {
                reason = $"The native output has {total - offset} trailing bytes at frame {frames + 1} "
                    + $"instead of the complete {frameLength}-byte frame.";
                return null;
            }

            frames++;
            offset += frameLength;
            stream.Seek(offset, SeekOrigin.Begin);
        }

        if (frames == 0)
        {
            reason = $"The native output holds no complete {FormatSummary()} frame ({total} bytes).";
            return null;
        }
        if (offset != total)
        {
            reason = $"The native output has trailing bytes after {frames} frames: {total - offset} bytes remain.";
            return null;
        }

        return new NativeMp3Info(frames, frames * (double)RequiredSamplesPerFrame / RequiredSampleRateHz,
            RequiredSampleRateHz, RequiredChannels, RequiredBitrateBps);
    }

    private static bool ReadHeader(FileStream stream, byte[] header, long offset)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return read == header.Length
            && header[0] == 0xFF
            && (header[1] & 0xE0) == 0xE0;
    }

    private static string? DescribeFrameProblem(byte[] header)
    {
        int versionBits = header[1] >> 3 & 0x03;
        int layerBits = header[1] >> 1 & 0x03;
        int bitrateIndex = header[2] >> 4;
        int sampleRateIndex = header[2] >> 2 & 0x03;
        int modeBits = header[3] >> 6;

        if (versionBits != 0x02)
            return $"the MPEG version is not MPEG-2 (version bits {versionBits})";
        if (layerBits != 0x01)
            return $"the layer is not Layer III (layer bits {layerBits})";
        if (bitrateIndex is 0 or 15)
            return $"the bitrate index {bitrateIndex} is free or invalid";
        if (sampleRateIndex == 3)
            return "the sample-rate index is reserved";
        if (modeBits != 0x03)
            return $"the channel mode is not mono (mode bits {modeBits})";
        if (SampleRatesMpeg2[sampleRateIndex] != RequiredSampleRateHz)
            return $"the sample rate {SampleRatesMpeg2[sampleRateIndex]} Hz is not {RequiredSampleRateHz} Hz";
        if (Mpeg2Bitrates[bitrateIndex] * 1000 != RequiredBitrateBps)
            return $"the bitrate {Mpeg2Bitrates[bitrateIndex] * 1000} bps is not {RequiredBitrateBps} bps";
        return null;
    }

    private static string FormatSummary() =>
        $"MPEG-2 Layer III {RequiredSampleRateHz} Hz mono {RequiredBitrateBps} bps";
}
