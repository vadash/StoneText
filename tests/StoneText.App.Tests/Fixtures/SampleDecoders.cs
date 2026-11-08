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
