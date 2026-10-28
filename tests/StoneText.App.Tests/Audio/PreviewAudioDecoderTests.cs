using System.Buffers.Binary;
using System.Globalization;
using StoneText.App.Audio;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The real bundled-FFmpeg preview decode path: every container a provider writes (MP3 from Edge,
/// WAV from Phonon, Ogg later) goes through one <see cref="BundledPreviewAudioDecoder.Decode"/> call and
/// comes back as the same in-memory mono 24 kHz 16-bit PCM buffer the wave-output device writes.
/// The Ogg copy named `.mp3` proves the container decision comes from the bytes, and the two
/// failure cases prove the message names the file the user asked for.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class BundledPreviewAudioDecoderTests
{
    private const int FrameToleranceMilliseconds = 60;

    [Fact]
    public void An_mp3_preview_decodes_to_mono_24khz_16bit_pcm_at_the_source_duration()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-mp3");
        string source = CreateContainer(caseDirectory, "preview.mp3", ["-c:a", "libmp3lame", "-b:a", "96k"]);

        AssertDecodesLikeSource(source);
    }

    [Fact]
    public void A_wav_preview_decodes_to_mono_24khz_16bit_pcm_at_the_source_duration()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-wav");
        string source = Path.Combine(caseDirectory, "preview.wav");
        File.Copy(FfmpegFixture.FixtureWav, source);

        AssertDecodesLikeSource(source);
    }

    [Fact]
    public void An_ogg_opus_preview_decodes_to_mono_24khz_16bit_pcm_at_the_source_duration()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-ogg");
        string source = CreateContainer(caseDirectory, "preview.ogg", ["-c:a", "libopus", "-f", "ogg"]);

        AssertDecodesLikeSource(source);
    }

    [Fact]
    public void An_ogg_preview_named_mp3_decodes_to_the_same_non_silent_pcm_because_the_bytes_decide()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-mislabeled");
        string ogg = CreateContainer(caseDirectory, "preview.ogg", ["-c:a", "libopus", "-f", "ogg"]);
        string mislabeled = Path.Combine(caseDirectory, "mislabeled.mp3");
        File.Copy(ogg, mislabeled);

        DecodedPreviewAudio honest = Decode(ogg);
        DecodedPreviewAudio renamed = Decode(mislabeled);

        Assert.Equal(honest.Pcm, renamed.Pcm);
        Assert.True(Peak(renamed.Pcm) > 0, "The renamed Ogg decoded to silence.");
        AssertCloseToSource(mislabeled, renamed);
    }

    [Fact]
    public void A_missing_preview_names_the_file_before_any_process_starts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-missing");
        string missing = Path.Combine(caseDirectory, "missing.mp3");

        PreviewDecodingException failure = Assert.Throws<PreviewDecodingException>(() => Decode(missing));

        Assert.Contains(missing, failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_text_file_named_mp3_fails_with_ffmpegs_own_error_text()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-decode-garbage");
        string notAudio = Path.Combine(caseDirectory, "garbage.mp3");
        File.WriteAllText(notAudio, "This is a sentence the user asked to hear, not audio.");

        PreviewDecodingException failure = Assert.Throws<PreviewDecodingException>(() => Decode(notAudio));

        Assert.Contains("garbage.mp3", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Error opening input", failure.Message, StringComparison.Ordinal);
    }

    private static DecodedPreviewAudio Decode(string path)
    {
        var decoder = new BundledPreviewAudioDecoder(FfmpegFixture.Tools);
        return decoder.Decode(path, CancellationToken.None);
    }

    private static void AssertDecodesLikeSource(string source)
    {
        DecodedPreviewAudio decoded = Decode(source);

        Assert.Equal(0, decoded.Pcm.Length % (DecodedPreviewAudio.Channels * (DecodedPreviewAudio.BitsPerSample / 8)));
        Assert.Equal(48000, DecodedPreviewAudio.BytesPerSecond);
        Assert.True(Peak(decoded.Pcm) > 0, "The decoded preview is silent.");
        AssertCloseToSource(source, decoded);
    }

    private static void AssertCloseToSource(string source, DecodedPreviewAudio decoded)
    {
        double sourceSeconds = MeasureSeconds(source);
        double deltaMilliseconds = Math.Abs(decoded.Duration.TotalSeconds - sourceSeconds) * 1000;
        Assert.True(
            deltaMilliseconds <= FrameToleranceMilliseconds,
            $"{Path.GetFileName(source)} measured {sourceSeconds:0.000} s; decoded {decoded.Duration.TotalSeconds:0.000} s.");
    }

    private static short Peak(byte[] pcm)
    {
        short peak = 0;
        for (int offset = 0; offset + 1 < pcm.Length; offset += 2)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(offset, 2));
            if (sample == short.MinValue)
                return short.MaxValue;
            if (Math.Abs((int)sample) > peak)
                peak = (short)Math.Abs((int)sample);
        }
        return peak;
    }

    private static string CreateContainer(string directory, string name, string[] codecArguments)
    {
        string destination = Path.Combine(directory, name);
        List<string> arguments =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-i", FfmpegFixture.FixtureWav,
            .. codecArguments,
            "-ar", DecodedPreviewAudio.SampleRateHz.ToString(CultureInfo.InvariantCulture),
            "-ac", DecodedPreviewAudio.Channels.ToString(CultureInfo.InvariantCulture),
            destination,
        ];
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath, arguments, directory, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static double MeasureSeconds(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            ["-hide_banner", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return double.Parse(result.StandardOutput.Trim(), CultureInfo.InvariantCulture);
    }
}
