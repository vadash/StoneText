using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The direct sample decode: a mono 16-bit PCM WAV decodes at its own rate with no bundled tool
/// process, preserving its samples so the pop detector reports the same time, while any other
/// shape keeps the FFmpeg fallback.
/// </summary>
public sealed class BundledSampleDecoderTests
{
    private const int WavHeaderBytes = 44;

    [Fact]
    public void A_mono_16bit_pcm_wav_decodes_directly_without_ffmpeg_and_keeps_the_pop()
    {
        string directory = WorkPaths.NewCaseDirectory("sample-decoder-direct-wav");
        string path = Path.Combine(directory, "pop.wav");
        byte[] wav = ConversionTestSupport.WavFrames(24_000);
        const int popSample = 12_000;
        BitConverter.GetBytes((short)30000).CopyTo(wav, WavHeaderBytes + (popSample * sizeof(short)));
        File.WriteAllBytes(path, wav);
        var tools = new FfmpegTools(
            Path.Combine(directory, "missing-ffmpeg.exe"),
            Path.Combine(directory, "missing-ffprobe.exe"));
        var decoder = new BundledSampleDecoder(tools);

        DecodedSamples decoded = decoder.Decode(path, CancellationToken.None);

        Assert.Equal(24_000, decoded.SampleRateHz);
        Assert.Equal(24_000, decoded.Samples.Length);
        Assert.Equal((short)30000, decoded.Samples[popSample]);
        IReadOnlyList<double> hits = NativePopDetector.Scan(decoded.Samples, decoded.SampleRateHz);
        Assert.Equal(0.5, Assert.Single(hits), 6);
    }

    [Fact]
    public void Non_wav_and_unsupported_wav_shapes_keep_the_ffmpeg_fallback()
    {
        string directory = WorkPaths.NewCaseDirectory("sample-decoder-fallback");
        string plain = Path.Combine(directory, "not.wav");
        File.WriteAllBytes(plain, "not a wav"u8.ToArray());
        string stereo = Path.Combine(directory, "stereo.wav");
        File.WriteAllBytes(stereo, ConversionTestSupport.WavFrames(100, channels: 2));
        var tools = new FfmpegTools(
            Path.Combine(directory, "missing-ffmpeg.exe"),
            Path.Combine(directory, "missing-ffprobe.exe"));
        var decoder = new BundledSampleDecoder(tools);

        Assert.Throws<OpusEncodingException>(() => decoder.Decode(plain, CancellationToken.None));
        Assert.Throws<OpusEncodingException>(() => decoder.Decode(stereo, CancellationToken.None));
    }

    [Fact]
    public void A_missing_file_is_a_sample_decoding_failure_before_any_fallback()
    {
        string directory = WorkPaths.NewCaseDirectory("sample-decoder-missing");
        var tools = new FfmpegTools(
            Path.Combine(directory, "missing-ffmpeg.exe"),
            Path.Combine(directory, "missing-ffprobe.exe"));
        var decoder = new BundledSampleDecoder(tools);

        Assert.Throws<SampleDecodingException>(
            () => decoder.Decode(Path.Combine(directory, "absent.wav"), CancellationToken.None));
    }
}
