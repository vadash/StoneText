using StoneText.App.Audio;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The voice package writer through the real bundled FFmpeg: the golden measure scan must hand the
/// encoder its measured loudness, so a save that only works against a recorded stderr cannot pass.
/// </summary>
[Trait("Tier", "Slow")]
public sealed class VoicePackageWriterRealAudioTests
{
    [Fact]
    public void Save_measures_the_golden_clip_and_encodes_the_pool()
    {
        string area = WorkPaths.NewCaseDirectory("voice-real-measure");
        string source = Path.Combine(area, "chapter.wav");
        GenerateSpeechLikeWav(FfmpegFixture.Tools, source, area);

        var request = new VoicePackageRequest(
            source,
            [
                new VoicePackageClip(0, 0, 6.0, "hello world, this is the golden clip.", true),
                new VoicePackageClip(1, 6.0, 6.0, "the second clip carries on here.", false),
            ],
            "Real Measure",
            VoiceGender.Female,
            VoiceAccent.Us,
            "",
            "edge",
            area);

        VoicePackageSaveResult result = new BundledVoicePackageWriter(FfmpegFixture.Tools)
            .Save(request, CancellationToken.None);

        Assert.Equal(2, result.ClipFiles.Count);
        foreach (string clip in result.ClipFiles)
        {
            Assert.True(new FileInfo(clip).Length > 44, $"{clip} carries no PCM payload");
        }
    }

    private static void GenerateSpeechLikeWav(FfmpegTools tools, string destination, string workingDirectory)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            tools.FfmpegPath,
            [
                "-hide_banner",
                "-nostdin",
                "-v", "error",
                "-f", "lavfi",
                "-i", "sine=frequency=220:duration=12",
                "-af", "volume=12dB",
                "-ac", "1",
                "-ar", "44100",
                "-y",
                destination,
            ],
            workingDirectory,
            TimeSpan.FromSeconds(60),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, "the fixture waveform could not be generated: " + result.StandardError);
    }
}
