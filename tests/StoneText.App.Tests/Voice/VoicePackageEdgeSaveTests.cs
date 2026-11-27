using System.Buffers.Binary;
using System.Text;
using StoneText.App.Audio;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The save-path edge step through a scripted encoder that writes real mono 24 kHz 16-bit WAV
/// bytes: an over-long leading silence is trimmed to 300 ms and the metadata duration comes from
/// the rewritten header, while a clip the edge step skips is kept byte-for-byte and the save
/// still commits the package.
/// </summary>
public sealed class VoicePackageEdgeSaveTests
{
    private const int Rate = 24000;

    private const int Edge = 7200;

    private const string MeasureJson = """
        {
          "input_i" : "-20.50",
          "input_tp" : "-2.00",
          "input_lra" : "8.00",
          "input_thresh" : "-34.20"
        }
        """;

    [Fact]
    public void Save_trims_an_over_long_leading_silence_to_300ms_and_records_the_rewritten_duration()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edge-trim");
        byte[] encoded = Pcm16Wav.Encode([.. new short[Rate], .. Speech(Rate), .. new short[Rate / 2]]);
        (FfmpegTools tools, ScriptedRunner runner) = Fixture(area, encoded);

        VoicePackageSaveResult result = new BundledVoicePackageWriter(tools, runner.Run)
            .Save(Request(area, durationSeconds: 2.5), CancellationToken.None);

        short[] samples = Pcm16Wav.Decode(File.ReadAllBytes(result.ClipFiles.Single())).Samples;
        Assert.Equal(Edge + Rate + Edge, samples.Length);
        Assert.All(samples[..Edge], sample => Assert.Equal((short)0, sample));
        Assert.True(Math.Abs(samples[Edge]) > ClipEdgeSilence.Threshold);
        Assert.All(samples[^Edge..], sample => Assert.Equal((short)0, sample));
        Assert.Equal(1.6, ClipDuration(result.PackageDirectory), 3);
    }

    [Fact]
    public void Save_keeps_an_all_quiet_clip_as_encoded_and_still_commits_the_package()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edge-skip");
        byte[] encoded = Pcm16Wav.Encode(new short[Rate]);
        (FfmpegTools tools, ScriptedRunner runner) = Fixture(area, encoded);

        VoicePackageSaveResult result = new BundledVoicePackageWriter(tools, runner.Run)
            .Save(Request(area, durationSeconds: 2.5), CancellationToken.None);

        Assert.True(File.Exists(result.MetadataPath));
        Assert.Equal(encoded, File.ReadAllBytes(result.ClipFiles.Single()));
        Assert.Equal(1.0, ClipDuration(result.PackageDirectory), 3);
    }

    private static (FfmpegTools Tools, ScriptedRunner Runner) Fixture(string area, byte[] encoded)
    {
        File.WriteAllText(Path.Combine(area, "chapter.wav"), "fake chapter audio");
        string ffmpeg = Path.Combine(area, "ffmpeg.exe");
        string ffprobe = Path.Combine(area, "ffprobe.exe");
        File.WriteAllBytes(ffmpeg, [9]);
        File.WriteAllBytes(ffprobe, [9]);
        return (new FfmpegTools(ffmpeg, ffprobe), new ScriptedRunner(encoded));
    }

    private static VoicePackageRequest Request(string area, double durationSeconds) =>
        new(
            Path.Combine(area, "chapter.wav"),
            [
                new VoicePackageClip(
                    0, 0, durationSeconds, "the only clip.", true,
                    [new VoicePiece("001", 0, durationSeconds, "the only clip.")]),
            ],
            "Edge Voice",
            VoiceGender.Female,
            VoiceAccent.Us,
            "",
            "edge",
            area);

    private static short[] Speech(int length)
    {
        var samples = new short[length];
        for (int index = 0; index < length; index++)
            samples[index] = (short)(index % 2 == 0 ? 1000 : -1000);
        return samples;
    }

    private static double ClipDuration(string packageDirectory)
    {
        double? duration = VoicePackageClips.Read(packageDirectory).Clips.Single().DurationSeconds;
        Assert.True(duration.HasValue, "The saved WAV header must carry a duration.");
        return duration.GetValueOrDefault();
    }

    private sealed class ScriptedRunner(byte[] encoded)
    {
        public ToolRunResult Run(
            string executable,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan deadline,
            CancellationToken cancellation)
        {
            if (arguments.Any(argument => argument.Contains("loudnorm=print_format=json", StringComparison.Ordinal)))
                return new ToolRunResult(0, "", MeasureJson);
            string destination = arguments[^1];
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, encoded);
            return new ToolRunResult(0, "", "");
        }
    }
}

internal static class Pcm16Wav
{
    private const int SampleRate = 24000;

    public static byte[] Encode(short[] samples)
    {
        int dataBytes = samples.Length * 2;
        using var stream = new MemoryStream(44 + dataBytes);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)(36 + dataBytes));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16u);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((uint)SampleRate);
        writer.Write((uint)(SampleRate * 2));
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write((uint)dataBytes);
        foreach (short sample in samples)
            writer.Write(sample);
        writer.Flush();
        return stream.ToArray();
    }

    public static void Write(string path, short[] samples) =>
        File.WriteAllBytes(path, Encode(samples));

    public static (int SampleRateHz, short[] Samples) Decode(byte[] bytes)
    {
        int sampleRate = 0;
        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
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
}
