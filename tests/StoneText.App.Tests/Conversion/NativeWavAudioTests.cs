using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Native PCM WAV validation: the duration comes from the RIFF header's own byte counts, the file
/// must be PCM of exactly the declared shape, and a WAV output is never attributed a bitrate. A
/// truncated, padded, or non-PCM file is a visible failure, so a WAV chunk cannot be committed as
/// audio the frozen conversion did not describe.
/// </summary>
public sealed class NativeWavAudioTests
{
    private static readonly TtsAudioFormat Declared = ScriptedProviderDescriptions.WavFormat;

    [Fact]
    public void A_pcm_wav_measures_its_duration_from_the_riff_header()
    {
        int frames = 24000;
        string path = WriteFile("wav-valid", ConversionTestSupport.WavFrames(frames));

        NativeAudioInfo info = NativeAudio.Measure(path, Declared);

        Assert.Equal("wav", info.Container);
        Assert.Equal(1.0, info.DurationSeconds, 6);
        Assert.Equal(24000, info.SampleRateHz);
        Assert.Equal(1, info.Channels);
        Assert.Null(info.TargetBitrateBps);
        Assert.Equal(16, info.BitsPerSample);
    }

    [Fact]
    public void A_wav_of_a_half_second_measures_half_a_second()
    {
        string path = WriteFile("wav-half", ConversionTestSupport.WavFrames(3000));

        NativeAudioInfo info = NativeAudio.Measure(path, Declared);

        Assert.Equal(0.125, info.DurationSeconds, 6);
    }

    [Fact]
    public void A_wav_whose_data_chunk_ends_inside_a_frame_is_rejected()
    {
        byte[] bytes = ConversionTestSupport.WavFrames(4);
        // Drop one byte from the data chunk: the frame count is no longer whole.
        string path = WriteFile("wav-odd", bytes[..^1]);

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("RIFF", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_wav_with_trailing_bytes_is_rejected()
    {
        byte[] bytes = ConversionTestSupport.WavFrames(2);
        string path = WriteFile("wav-trailing", [.. bytes, 0x00, 0x00]);

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("trailing", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_that_is_not_a_riff_wave_is_rejected()
    {
        string path = WriteFile("wav-not-riff", "not a wav file"u8.ToArray());

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("RIFF", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_wav_of_another_sample_rate_is_rejected()
    {
        string path = WriteFile("wav-other-rate", ConversionTestSupport.WavFrames(100, sampleRateHz: 16000));

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("declared format", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_wav_of_another_channel_count_is_rejected()
    {
        string path = WriteFile("wav-stereo", ConversionTestSupport.WavFrames(100, channels: 2));

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("declared format", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_declared_format_naming_a_bitrate_cannot_describe_a_wav()
    {
        string path = WriteFile("wav-bitrate", ConversionTestSupport.WavFrames(10));
        var declared = new TtsAudioFormat("wav", 24000, 1, targetBitrateBps: 96000, bitsPerSample: 16);

        Assert.Null(NativeWavAudio.TryMeasure(path, declared, out string? reason));
        Assert.Contains("bitrate", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_empty_data_chunk_is_rejected()
    {
        string path = WriteFile("wav-empty-data", ConversionTestSupport.WavFrames(0));

        Assert.Null(NativeWavAudio.TryMeasure(path, Declared, out string? reason));
        Assert.Contains("no samples", reason, StringComparison.OrdinalIgnoreCase);
    }

    private static string WriteFile(string label, byte[] bytes)
    {
        string directory = Infrastructure.WorkPaths.NewCaseDirectory(label);
        string path = Path.Combine(directory, "audio.wav");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
