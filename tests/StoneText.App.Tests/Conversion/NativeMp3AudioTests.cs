using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Strict native MP3 validation: complete frames only, every frame the declared profile (MPEG-2
/// Layer III, 24 kHz, mono, 96 kbps), and exact consumption of the file, so an empty, partial, or
/// wrongly encoded provider output can never be committed as speech.
/// </summary>
public sealed class NativeMp3AudioTests
{
    [Fact]
    public void A_complete_frame_chain_measures_its_duration_and_declared_format()
    {
        string path = WriteFile("native-valid", ConversionTestSupport.NativeFrames(63));

        NativeAudioInfo info = NativeMp3Audio.Measure(path, EdgeProvider.NativeFormat);

        Assert.Equal("mp3", info.Container);
        Assert.Equal(63 * 576 / 24000.0, info.DurationSeconds, 6);
        Assert.Equal(24000, info.SampleRateHz);
        Assert.Equal(1, info.Channels);
        Assert.Equal(96000, info.TargetBitrateBps);
        Assert.Null(info.BitsPerSample);
        Assert.NotNull(NativeMp3Audio.TryMeasure(path, EdgeProvider.NativeFormat, out string? reason));
        Assert.Null(reason);
    }

    [Fact]
    public void A_truncated_trailing_frame_is_rejected()
    {
        string path = WriteFile("native-partial", ConversionTestSupport.PartialFrames(3));

        Assert.Null(NativeMp3Audio.TryMeasure(path, EdgeProvider.NativeFormat, out string? reason));
        Assert.Contains("trailing", reason, StringComparison.OrdinalIgnoreCase);
        InvalidNativeAudioException failure = Assert.Throws<InvalidNativeAudioException>(
            () => NativeMp3Audio.Measure(path, EdgeProvider.NativeFormat));
        Assert.Contains("trailing", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_zero_byte_file_is_rejected()
    {
        string path = WriteFile("native-empty", []);

        Assert.Null(NativeMp3Audio.TryMeasure(path, EdgeProvider.NativeFormat, out string? reason));
        Assert.Contains("frame", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidNativeAudioException>(() => NativeMp3Audio.Measure(path, EdgeProvider.NativeFormat));
    }

    [Fact]
    public void A_stereo_frame_chain_is_rejected()
    {
        string path = WriteFile("native-stereo", ConversionTestSupport.StereoFrames(2));

        Assert.Null(NativeMp3Audio.TryMeasure(path, EdgeProvider.NativeFormat, out string? reason));
        Assert.Contains("mono", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_chain_at_another_sample_rate_and_version_is_rejected()
    {
        string path = WriteFile("native-mpeg1", ConversionTestSupport.Mpeg1Frames(2));

        Assert.Null(NativeMp3Audio.TryMeasure(path, EdgeProvider.NativeFormat, out string? reason));
        Assert.Contains("sample rate", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_chain_that_disagrees_with_a_declared_wav_format_is_rejected()
    {
        string path = WriteFile("native-mp3-as-wav", ConversionTestSupport.NativeFrames(2));

        Assert.Null(NativeMp3Audio.TryMeasure(
            path, new TtsAudioFormat("mp3", 24000, 1, bitsPerSample: 16), out string? reason));
        Assert.Contains("bitrate", reason, StringComparison.OrdinalIgnoreCase);
    }

    private static string WriteFile(string label, byte[] bytes)
    {
        string directory = Infrastructure.WorkPaths.NewCaseDirectory(label);
        string path = Path.Combine(directory, "audio.mp3");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
