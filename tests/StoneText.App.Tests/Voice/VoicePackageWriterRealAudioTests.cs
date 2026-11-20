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
                new VoicePackageClip(
                    0, 0, 5.3, "hello world, this is the golden clip.", true,
                    [
                        new VoicePiece("001", 0.0, 2.5, "hello world,"),
                        new VoicePiece("001", 3.0, 5.5, "this is the golden clip."),
                    ]),
                new VoicePackageClip(
                    1, 6.0, 5.3, "the second clip carries on here.", false,
                    [
                        new VoicePiece("001", 6.0, 8.5, "the second clip"),
                        new VoicePiece("001", 9.0, 11.5, "carries on here."),
                    ]),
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
            Assert.InRange(duration, 5.85, 5.95);
            Assert.Equal(Math.Round(samples.Length / 24000.0, 3), duration, 3);
        }
    }

    [Fact]
    public void Save_joins_two_pieces_with_exactly_300ms_of_silence()
    {
        string area = WorkPaths.NewCaseDirectory("voice-real-join");
        string source = Path.Combine(area, "chapter.wav");
        const int rate = 24000;
        var samples = new List<short>();
        samples.AddRange(Tone(rate, seconds: 1.2));
        samples.AddRange(new short[(int)(rate * 2.0)]);
        samples.AddRange(Tone(rate, seconds: 1.2));
        samples.AddRange(new short[(int)(rate * 0.5)]);
        samples.AddRange(Tone(rate, seconds: 1.2));
        samples.AddRange(new short[rate]);
        WriteWav(source, [.. samples]);
        var request = new VoicePackageRequest(
            source,
            [
                new VoicePackageClip(
                    0, 0, 5.0, "first tone, second tone.", true,
                    [
                        new VoicePiece("001", 0.0, 1.4, "first tone,"),
                        new VoicePiece("001", 3.0, 6.1, "second tone."),
                    ]),
            ],
            "Real Join",
            VoiceGender.Female,
            VoiceAccent.Us,
            "",
            "edge",
            area);

        VoicePackageSaveResult result = new BundledVoicePackageWriter(FfmpegFixture.Tools)
            .Save(request, CancellationToken.None);

        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        double duration = metadata.RootElement.GetProperty("clips").EnumerateArray()
            .Single().GetProperty("duration").GetDouble();
        // 2.9 s of speech with its interior pause, one 300 ms join, and the two 300 ms edges.
        // Each piece span carries 200 ms of quiet at the join; trimming it before the insert keeps
        // the seam at 300 ms instead of stacking the join on top of it.
        Assert.InRange(duration, 4.9, 5.1);
    }

    private static IEnumerable<short> Tone(int rate, double seconds)
    {
        int count = (int)(rate * seconds);
        for (int index = 0; index < count; index++)
            yield return (short)(8000 * Math.Sin(2 * Math.PI * 220 * index / rate));
    }

    private static void WriteWav(string path, short[] samples)
    {
        int dataBytes = samples.Length * 2;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)(36 + dataBytes));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16u);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((uint)24000);
        writer.Write((uint)(24000 * 2));
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write((uint)dataBytes);
        foreach (short sample in samples)
            writer.Write(sample);
        writer.Flush();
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
