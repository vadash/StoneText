using System.Text;
using StoneText.App.Audio;
using StoneText.App.Speech;

namespace StoneText.App.Conversion;

/// <summary>A well-formed native WAV of the declared shape whose data chunk holds no samples:
/// the provider produced no audio rather than failing to write one.</summary>
internal sealed class EmptyNativeAudioException(string message) : InvalidNativeAudioException(message);

/// <summary>
/// Strict independent validation of a provider's native PCM WAV output against the format the
/// provider declared: the file must start with a RIFF/WAVE header whose declared size is the file,
/// carry a PCM <c>fmt </c> chunk before a <c>data</c> chunk, and hold a whole number of frames of
/// the declared sample rate, channel count, and sample width. The duration comes from the RIFF
/// header's own byte counts, so a WAV chunk is never given a bitrate it does not have, and a
/// truncated or padded file is a failure rather than acceptable audio. A well-formed file of the
/// declared shape whose data chunk holds no samples is the provider producing no audio, so it is
/// reported as <see cref="EmptyNativeAudioException"/> and the provider can treat it as retryable.
/// </summary>
internal static class NativeWavAudio
{
    public const string Container = "wav";

    private const int PcmFormat = 1;

    private const int HeaderBytes = 12;

    public static NativeAudioInfo Measure(string path, TtsAudioFormat expected)
    {
        NativeAudioInfo? measured = TryMeasure(path, expected, out string? reason, out bool empty);
        if (measured is not null)
            return measured;
        string message = reason ?? $"Not a native WAV file: {path}";
        throw empty ? new EmptyNativeAudioException(message) : new InvalidNativeAudioException(message);
    }

    /// <summary>Measures the file, or returns null with a reason naming the rejected chunk or byte.</summary>
    public static NativeAudioInfo? TryMeasure(string path, TtsAudioFormat expected, out string? reason) =>
        TryMeasure(path, expected, out reason, out _);

    /// <summary>
    /// Reads a mono 16-bit PCM WAV directly at the header's own sample rate, preserving every
    /// sample value. Returns null for any other shape or an unreadable file, so the caller can
    /// keep its FFmpeg fallback.
    /// </summary>
    internal static DecodedSamples? TryDecodeMonoPcm16(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (bytes.Length < HeaderBytes
            || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            return null;
        }
        long riffEnd = ReadUInt32(bytes, 4) + 8L;
        if (riffEnd != bytes.Length)
            return null;
        int? sampleRateHz = null;
        long offset = HeaderBytes;
        while (offset + 8 <= riffEnd)
        {
            string chunkId = Encoding.ASCII.GetString(bytes, (int)offset, 4);
            long chunkSize = ReadUInt32(bytes, (int)offset + 4);
            long payload = offset + 8;
            if (payload + chunkSize > riffEnd)
                return null;
            if (chunkId == "fmt ")
            {
                if (chunkSize < 16
                    || ReadUInt16(bytes, (int)payload) != PcmFormat
                    || ReadUInt16(bytes, (int)payload + 2) != 1
                    || ReadUInt16(bytes, (int)payload + 14) != 16)
                {
                    return null;
                }
                int rate = (int)ReadUInt32(bytes, (int)payload + 4);
                int blockAlign = ReadUInt16(bytes, (int)payload + 12);
                if (rate <= 0
                    || blockAlign != 2
                    || ReadUInt32(bytes, (int)payload + 8) != (long)rate * 2)
                {
                    return null;
                }
                sampleRateHz = rate;
            }
            else if (chunkId == "data")
            {
                if (sampleRateHz is not { } rate || chunkSize <= 0 || chunkSize % 2 != 0)
                    return null;
                short[] samples = new short[chunkSize / 2];
                Buffer.BlockCopy(bytes, (int)payload, samples, 0, (int)chunkSize);
                return new DecodedSamples(samples, rate);
            }
            offset = payload + chunkSize + (chunkSize & 1);
        }
        return null;
    }

    private static NativeAudioInfo? TryMeasure(
        string path, TtsAudioFormat expected, out string? reason, out bool empty)
    {
        reason = null;
        empty = false;
        if (expected.TargetBitrateBps is not null)
        {
            reason = $"The declared WAV format '{expected.Profile}' names a target bitrate, "
                + "but a PCM WAV container carries none.";
            return null;
        }
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = $"The native output could not be read: {ex.Message}";
            return null;
        }
        if (bytes.Length < HeaderBytes
            || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            reason = $"The native output is not a RIFF/WAVE file, which the declared format '{expected.Profile}' requires.";
            return null;
        }

        long riffEnd = ReadUInt32(bytes, 4) + 8L;
        if (riffEnd < HeaderBytes || riffEnd > bytes.Length)
        {
            reason = $"The RIFF header declares {riffEnd} bytes, but the file holds {bytes.Length}.";
            return null;
        }
        if (riffEnd < bytes.Length)
        {
            reason = $"The native output has {bytes.Length - riffEnd} trailing bytes after the RIFF chunk.";
            return null;
        }

        FormatChunk? format = null;
        long offset = HeaderBytes;
        while (offset + 8 <= riffEnd)
        {
            string chunkId = Encoding.ASCII.GetString(bytes, (int)offset, 4);
            long chunkSize = ReadUInt32(bytes, (int)offset + 4);
            long payload = offset + 8;
            if (payload + chunkSize > riffEnd)
            {
                reason = $"The '{chunkId}' chunk at byte {offset} declares {chunkSize} bytes, "
                    + $"which runs past the RIFF chunk's end at {riffEnd}.";
                return null;
            }
            if (chunkId == "fmt ")
            {
                if (chunkSize < 16)
                {
                    reason = $"The 'fmt ' chunk at byte {offset} holds {chunkSize} bytes; PCM needs 16.";
                    return null;
                }
                format = new FormatChunk(
                    ReadUInt16(bytes, (int)payload),
                    ReadUInt16(bytes, (int)payload + 2),
                    (int)ReadUInt32(bytes, (int)payload + 4),
                    ReadUInt32(bytes, (int)payload + 8),
                    ReadUInt16(bytes, (int)payload + 12),
                    ReadUInt16(bytes, (int)payload + 14));
            }
            else if (chunkId == "data")
            {
                if (format is null)
                {
                    reason = $"The 'data' chunk at byte {offset} precedes any 'fmt ' chunk.";
                    return null;
                }
                return MeasureData(format, chunkSize, (int)payload, expected, out reason, out empty);
            }
            offset = payload + chunkSize + (chunkSize & 1);
        }

        reason = format is null
            ? "The native output holds no 'fmt ' chunk."
            : "The native output holds no 'data' chunk.";
        return null;
    }

    private static NativeAudioInfo? MeasureData(
        FormatChunk format, long dataSize, int dataOffset, TtsAudioFormat expected,
        out string? reason, out bool empty)
    {
        reason = null;
        empty = false;
        string measured = $"{format.SampleRateHz} Hz {format.Channels}-channel {format.BitsPerSample}-bit PCM";
        if (format.AudioFormat != PcmFormat)
        {
            reason = $"The native output is not PCM WAV: audio format {format.AudioFormat} is not PCM.";
            return null;
        }
        if (format.Channels <= 0 || format.BitsPerSample <= 0 || format.BitsPerSample % 8 != 0)
        {
            reason = $"The 'fmt ' chunk names an unusable format: {measured}.";
            return null;
        }
        int blockAlign = format.Channels * (format.BitsPerSample / 8);
        if (format.BlockAlign != blockAlign)
        {
            reason = $"The 'fmt ' chunk names block align {format.BlockAlign}, but {measured} needs {blockAlign}.";
            return null;
        }
        if (format.ByteRate != (long)format.SampleRateHz * blockAlign)
        {
            reason = $"The 'fmt ' chunk names {format.ByteRate} bytes per second, "
                + $"but {measured} needs {(long)format.SampleRateHz * blockAlign}.";
            return null;
        }
        if (format.SampleRateHz != expected.SampleRateHz
            || format.Channels != expected.Channels
            || (expected.BitsPerSample is { } declaredBits && format.BitsPerSample != declaredBits))
        {
            reason = $"The native output is {measured}, not the declared format '{expected.Profile}'.";
            return null;
        }
        if (dataSize <= 0)
        {
            reason = $"The 'data' chunk at byte {dataOffset} holds no samples.";
            empty = true;
            return null;
        }
        if (dataSize % blockAlign != 0)
        {
            reason = $"The 'data' chunk at byte {dataOffset} holds {dataSize} bytes, "
                + $"which is not a whole number of {blockAlign}-byte frames.";
            return null;
        }

        long frames = dataSize / blockAlign;
        return new NativeAudioInfo(
            Container,
            frames / (double)format.SampleRateHz,
            format.SampleRateHz,
            format.Channels,
            TargetBitrateBps: null,
            format.BitsPerSample);
    }

    private sealed record FormatChunk(
        int AudioFormat, int Channels, int SampleRateHz, long ByteRate, int BlockAlign, int BitsPerSample);

    private static int ReadUInt16(byte[] bytes, int offset) => bytes[offset] | (bytes[offset + 1] << 8);

    private static long ReadUInt32(byte[] bytes, int offset) =>
        bytes[offset] | ((long)bytes[offset + 1] << 8) | ((long)bytes[offset + 2] << 16)
        | ((long)bytes[offset + 3] << 24);
}
