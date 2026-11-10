using System.Buffers.Binary;
using System.Text.Json;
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
        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        foreach (JsonElement entry in metadata.RootElement.GetProperty("clips").EnumerateArray())
        {
            string path = Path.Combine(result.PackageDirectory, entry.GetProperty("file").GetString()!);
            (int sampleRate, short[] samples) = ReadPcm16Wav(path);
            Assert.Equal(24000, sampleRate);
            Assert.All(samples[..7200], sample => Assert.True(Math.Abs((int)sample) <= ClipEdgeSilence.Threshold));
            Assert.All(samples[^7200..], sample => Assert.True(Math.Abs((int)sample) <= ClipEdgeSilence.Threshold));
            double duration = entry.GetProperty("duration").GetDouble();
            Assert.InRange(duration, 6.5, 6.7);
            Assert.Equal(Math.Round(samples.Length / 24000.0, 3), duration, 3);
        }
    }

    private static (int SampleRateHz, short[] Samples) ReadPcm16Wav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int sampleRate = 0;
        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            if (bytes.AsSpan(offset, 4).SequenceEqual("fmt "u8))
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 12, 4));
            else if (bytes.AsSpan(offset, 4).SequenceEqual("data"u8))
            {
                short[] samples = new short[size / 2];
                for (int index = 0; index < samples.Length; index++)
                {
                    samples[index] = BinaryPrimitives.ReadInt16LittleEndian(
                        bytes.AsSpan(offset + 8 + index * 2, 2));
                }
                return (sampleRate, samples);
            }
            offset += 8 + size + (size & 1);
        }
        throw new InvalidOperationException("the saved clip holds no data chunk");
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
