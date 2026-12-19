using StoneText.App.Audio;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// The sample decoder a conversion test binds when it wants the commit gate's pop check inert:
/// every file decodes to one second of silence, so no chunk trips and no process starts. A test
/// that proves the gate binds a decoder that returns the audio it wants instead.
/// </summary>
internal sealed class SilentSampleDecoder : ISampleDecoder
{
    public const int SampleRateHz = 24000;

    public static SilentSampleDecoder Instance { get; } = new();

    public DecodedSamples Decode(string path, CancellationToken cancellation) =>
        new(new short[SampleRateHz], SampleRateHz);
}

/// <summary>
/// The sample decoder a conversion test binds by default: one second of quiet speech-like tone,
/// so a synthetic chunk passes the silence, clipping, DC, and active-frame gates the way real
/// provider speech does and the run attempts each chunk once. The tone ignores the file it was
/// asked to decode, so a test that puts a defect in the audio binds a decoder that reads the
/// file instead.
/// </summary>
internal sealed class SpeechSampleDecoder : ISampleDecoder
{
    public const int SampleRateHz = 24000;

    public static SpeechSampleDecoder Instance { get; } = new();

    public DecodedSamples Decode(string path, CancellationToken cancellation)
    {
        var samples = new short[SampleRateHz];
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] = (short)Math.Round(
                4096.0 * Math.Sin(2.0 * Math.PI * 1000.0 * index / SampleRateHz));
        }
        return new DecodedSamples(samples, SampleRateHz);
    }
}

/// <summary>
/// The sample decoder a conversion test binds to scan audio its scripted provider wrote: it reads
/// the canonical 44-byte RIFF/WAVE header the test fixture writes and returns that file's mono
/// 16-bit samples, so a pop is only detected where the test put one.
/// </summary>
internal sealed class WavPcmSampleDecoder : ISampleDecoder
{
    private const int HeaderBytes = 44;

    public const int SampleRateHz = 24000;

    public DecodedSamples Decode(string path, CancellationToken cancellation)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int dataBytes = bytes.Length - HeaderBytes;
        short[] samples = new short[dataBytes / sizeof(short)];
        if (dataBytes > 0)
            Buffer.BlockCopy(bytes, HeaderBytes, samples, 0, samples.Length * sizeof(short));
        return new DecodedSamples(samples, SampleRateHz);
    }
}

/// <summary>
/// The sample decoder a test binds to give every chunk one second of a 1 kHz tone at the test's
/// amplitude, so the commit gate sees predictable audio without touching a native file.
/// </summary>
internal sealed class ToneSampleDecoder(double amplitude = 0.25) : ISampleDecoder
{
    private const int Rate = 48000;
    private const double Frequency = 1000.0;

    public DecodedSamples Decode(string path, CancellationToken cancellation)
    {
        var samples = new short[Rate];
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] = (short)Math.Round(
                amplitude * 32767.0 * Math.Sin(2.0 * Math.PI * Frequency * index / Rate));
        }
        return new DecodedSamples(samples, Rate);
    }
}
