using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The real bundled-FFmpeg export path on real native audio: one ordered decode-to-encode pass
/// into Ogg Opus, mono, VBR at the requested nominal bitrate, 24 kHz provider input used
/// directly, inherited metadata stripped, and only the numeric title plus a consecutive track
/// number left player-visible. A chapter part can mix the native chunk formats the providers
/// produce, so the mixed MP3 and WAV cases prove the exported duration is the sum of the sources.
/// Probe and decode evidence comes from the same bundled pair the application ships.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class OpusPartEncoderTests
{
    private static readonly string[] PartTags = ["encoder", "title", "track"];

    [Fact]
    public void Encodes_ordered_24khz_native_chunks_into_one_mono_ogg_opus_part_with_numeric_tags()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder");
        string first = CreateNativeChunk(caseDirectory, "chunk-000000.mp3", "Chapter One — the spoiler title");
        string second = CreateNativeChunk(caseDirectory, "chunk-000001.mp3", "");
        Assert.Equal(24000, Probe(first).SampleRate);

        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                [first, second],
                Path.Combine(caseDirectory, "work"),
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1),
            CancellationToken.None);

        Assert.True(File.Exists(destination));
        Assert.Equal("ogg", part.Container);
        Assert.Equal("opus", part.Codec);
        Assert.Equal(1, part.Channels);
        Assert.Equal(48000, part.SampleRateHz);
        Assert.InRange(part.DurationSeconds, 1.0, 1.12);
        Assert.Equal(PartTags, part.Tags.Keys.OrderBy(key => key).ToArray());
        Assert.Equal("000100", part.Tags["title"]);
        Assert.Equal("1", part.Tags["track"]);

        // The container's own measured rate follows the requested nominal rate; the source tag
        // ("Chapter One — the spoiler title") never reaches the player surface.
        double measuredBitrate = part.SizeBytes * 8 / part.DurationSeconds;
        Assert.InRange(measuredBitrate, 35000, 80000);
        Assert.DoesNotContain(part.Tags.Values, value => value.Contains("spoiler", StringComparison.OrdinalIgnoreCase));
        ProbePaths(destination, part, "000100", "1");
    }

    [Fact]
    public void The_nominal_bitrate_is_the_encoder_target_and_compression_level_is_applied()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-policy");
        string chunk = CreateNativeChunk(caseDirectory, "chunk-000000.mp3", "");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        long EncodeAt(int bitrate, int compression)
        {
            string destination = Path.Combine(caseDirectory, $"part-{bitrate}-{compression}.tmp");
            EncodedPart part = encoder.Encode(
                new PartEncodingRequest(
                    destination,
                    [chunk],
                    Path.Combine(caseDirectory, "work"),
                    bitrate,
                    compression,
                    "000100",
                    1),
                CancellationToken.None);
            return part.SizeBytes;
        }

        long low = EncodeAt(24000, 7);
        long high = EncodeAt(96000, 7);
        Assert.True(high > low * 2, $"96 kbps produced {high} bytes; 24 kbps produced {low}.");
    }

    [Fact]
    public void Missing_committed_audio_fails_before_any_process_starts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-missing");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        OpusEncodingException failure = Assert.Throws<OpusEncodingException>(() => encoder.Encode(
            new PartEncodingRequest(
                Path.Combine(caseDirectory, "out.tmp"),
                [Path.Combine(caseDirectory, "missing.mp3")],
                Path.Combine(caseDirectory, "work"),
                48000,
                7,
                "000100",
                1),
            CancellationToken.None));
        Assert.Contains("missing.mp3", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mixed_mp3_and_wav_chunks_export_the_summed_duration_with_no_leftover_work_file()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-mixed");
        string[] sources =
        [
            CreateNativeChunk(caseDirectory, "chunk-000000.mp3", ""),
            CreateWavChunk(caseDirectory, "chunk-000001.wav"),
            CreateNativeChunk(caseDirectory, "chunk-000002.mp3", ""),
            CreateWavChunk(caseDirectory, "chunk-000003.wav"),
            CreateNativeChunk(caseDirectory, "chunk-000004.mp3", ""),
            CreateWavChunk(caseDirectory, "chunk-000005.wav"),
        ];
        Assert.Equal("mp3", Probe(sources[0]).Codec);
        Assert.Equal("pcm_s16le", Probe(sources[1]).Codec);
        double expectedSeconds = sources.Sum(MeasureSeconds);
        string workDirectory = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workDirectory);
        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                sources,
                workDirectory,
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1),
            CancellationToken.None);

        Assert.Equal("opus", part.Codec);
        Assert.Equal(1, part.Channels);
        Assert.Equal(48000, part.SampleRateHz);
        Assert.Equal("000100", part.Tags["title"]);
        Assert.Equal("1", part.Tags["track"]);
        Assert.InRange(part.DurationSeconds, expectedSeconds - 0.05, expectedSeconds + 0.05);
        Assert.Empty(Directory.GetFiles(workDirectory));
        ProbePaths(destination, part, "000100", "1");
    }

    [Fact]
    public void A_two_source_part_with_a_sentence_gap_measures_the_summed_sources_plus_the_silence()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-gap");
        string[] sources =
        [
            CreateNativeChunk(caseDirectory, "chunk-000000.mp3", "", seconds: 0.5),
            CreateNativeChunk(caseDirectory, "chunk-000001.mp3", "", seconds: 0.5),
        ];
        double expectedSeconds = sources.Sum(MeasureSeconds) + 0.2;
        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                sources,
                Path.Combine(caseDirectory, "work"),
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1)
            {
                GapAfterSourceMs = [200, 0],
            },
            CancellationToken.None);

        Assert.InRange(part.DurationSeconds, expectedSeconds - 0.05, expectedSeconds + 0.05);
        Assert.Equal("000100", part.Tags["title"]);
        Assert.Equal("1", part.Tags["track"]);
        ProbePaths(destination, part, "000100", "1");
    }

    /// <summary>
    /// The largest part the planner can build: 27 chunks, because a part holds at most 54 000
    /// planned characters and one chunk holds at most 2 000. Alternating the two native containers
    /// also mixes MP3's 1 152-sample frames with WAV's whole frames, which is the alignment case
    /// most likely to drift; the exported part must still measure the sum of its sources and the
    /// whole encode must finish inside the deadline the application allows a part.
    /// </summary>
    [Fact]
    public void Twenty_seven_mixed_chunks_measure_the_summed_duration_inside_the_encode_deadline()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-worst-case");
        const int chunkCount = 27;
        var sources = new string[chunkCount];
        for (int index = 0; index < chunkCount; index++)
        {
            sources[index] = index % 2 == 0
                ? CreateNativeChunk(caseDirectory, $"chunk-{index:D6}.mp3", "", seconds: 0.2)
                : CreateWavChunk(caseDirectory, $"chunk-{index:D6}.wav", seconds: 0.2);
        }
        Assert.Equal(14, sources.Count(path => path.EndsWith(".mp3", StringComparison.Ordinal)));
        Assert.Equal(13, sources.Count(path => path.EndsWith(".wav", StringComparison.Ordinal)));
        double expectedSeconds = sources.Sum(MeasureSeconds);

        string workDirectory = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workDirectory);
        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        var stopwatch = Stopwatch.StartNew();
        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                sources,
                workDirectory,
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1),
            CancellationToken.None);
        stopwatch.Stop();

        Assert.Equal("ogg", part.Container);
        Assert.Equal("opus", part.Codec);
        Assert.Equal(1, part.Channels);
        Assert.Equal(48000, part.SampleRateHz);
        Assert.InRange(part.DurationSeconds, expectedSeconds - 0.05, expectedSeconds + 0.05);
        Assert.Equal("000100", part.Tags["title"]);
        Assert.Equal("1", part.Tags["track"]);
        Assert.True(
            stopwatch.Elapsed < BundledOpusPartEncoder.EncodeDeadline,
            $"{chunkCount} mixed chunks took {stopwatch.Elapsed.TotalSeconds:0.0} s to encode, "
                + $"which is not inside the {BundledOpusPartEncoder.EncodeDeadline.TotalMinutes:0} minute deadline.");
        Assert.Empty(Directory.GetFiles(workDirectory));
        ProbePaths(destination, part, "000100", "1");
    }

    [Fact]
    public void All_wav_chunks_export_into_one_playable_mono_48khz_opus_part()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-wav");
        string[] sources =
        [
            CreateWavChunk(caseDirectory, "chunk-000000.wav"),
            CreateWavChunk(caseDirectory, "chunk-000001.wav"),
        ];
        double expectedSeconds = sources.Sum(MeasureSeconds);
        string destination = Path.Combine(caseDirectory, "000200.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                sources,
                Path.Combine(caseDirectory, "work"),
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000200",
                TrackNumber: 2),
            CancellationToken.None);

        Assert.True(File.Exists(destination));
        Assert.Equal("ogg", part.Container);
        Assert.Equal("opus", part.Codec);
        Assert.Equal(1, part.Channels);
        Assert.Equal(48000, part.SampleRateHz);
        Assert.True(part.SizeBytes > 0);
        Assert.InRange(part.DurationSeconds, expectedSeconds - 0.05, expectedSeconds + 0.05);
        Assert.Equal("000200", part.Tags["title"]);
        Assert.Equal("2", part.Tags["track"]);
        ProbePaths(destination, part, "000200", "2");
    }

    [Fact]
    public void Leveled_tones_at_different_levels_export_at_matching_loudness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-leveling");
        const int rate = 24000;
        short[] quietSamples = ToneSamples(rate, amplitude: 0.04);
        short[] loudSamples = ToneSamples(rate, amplitude: 0.4);
        string quietPath = WriteToneWav(caseDirectory, "quiet.wav", quietSamples, rate);
        string loudPath = WriteToneWav(caseDirectory, "loud.wav", loudSamples, rate);
        ChunkLoudnessResult quietMeasurement = ChunkLoudness.Measure(quietSamples, rate);
        ChunkLoudnessResult loudMeasurement = ChunkLoudness.Measure(loudSamples, rate);
        double quietGain = ChunkLoudness.ComputeGainDb(
            quietMeasurement.ActiveRmsDbfs, quietMeasurement.PeakDbfs);
        double loudGain = ChunkLoudness.ComputeGainDb(
            loudMeasurement.ActiveRmsDbfs, loudMeasurement.PeakDbfs);
        Assert.InRange(quietGain, 10.5, 11.5);
        Assert.InRange(loudGain, -9.5, -8.5);

        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                [quietPath, loudPath],
                Path.Combine(caseDirectory, "work"),
                NominalBitrateBps: 96000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1)
            {
                InputGainDb = [quietGain, loudGain],
            },
            CancellationToken.None);

        Assert.InRange(part.DurationSeconds, 1.95, 2.1);
        short[] decoded = DecodePcm16(destination, 48000);
        int half = decoded.Length / 2;
        ChunkLoudnessResult first = ChunkLoudness.Measure(decoded[..half], 48000);
        ChunkLoudnessResult second = ChunkLoudness.Measure(decoded[half..], 48000);
        Assert.NotNull(first.ActiveRmsDbfs);
        Assert.NotNull(second.ActiveRmsDbfs);
        Assert.InRange(first.ActiveRmsDbfs.Value, -21.5, -18.5);
        Assert.InRange(second.ActiveRmsDbfs.Value, -21.5, -18.5);
        Assert.InRange(Math.Abs(first.ActiveRmsDbfs.Value - second.ActiveRmsDbfs.Value), 0.0, 1.5);
    }

    [Fact]
    public void Edge_trimming_shortens_each_chunk_and_keeps_each_seam_soft()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-edge-trim");
        string first = CreatePaddedToneWav(caseDirectory, "chunk-000000.wav", 1.0, 0.4, 0.4);
        string second = CreatePaddedToneWav(caseDirectory, "chunk-000001.wav", 1.0, 0.4, 0.4);
        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                [first, second],
                Path.Combine(caseDirectory, "work"),
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1)
            {
                GapAfterSourceMs = [280, 0],
                TrimChunkEdges = true,
            },
            CancellationToken.None);

        Assert.InRange(part.DurationSeconds, 2.22, 2.34);
        short[] decoded = DecodePcm16(destination, 48000);
        int maxJump = 0;
        for (int index = 1; index < decoded.Length; index++)
            maxJump = Math.Max(maxJump, Math.Abs(decoded[index] - decoded[index - 1]));
        Assert.True(maxJump < 3000, $"The trimmed part jumps by {maxJump} between adjacent samples at a seam.");

        int quietRun = 0;
        int longestQuietRun = 0;
        foreach (short sample in decoded)
        {
            if (Math.Abs((int)sample) <= 400)
            {
                quietRun++;
                longestQuietRun = Math.Max(longestQuietRun, quietRun);
            }
            else
            {
                quietRun = 0;
            }
        }
        Assert.True(
            longestQuietRun >= 9600,
            $"The seam gap holds only {longestQuietRun} quiet samples at 48 kHz.");
    }

    [Fact]
    public void Edge_trimming_handles_pure_silence_and_very_short_chunks_without_erroring()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opus-encoder-edge-silent");
        string silence = WriteToneWav(caseDirectory, "silence.wav", new short[12000], 24000);
        string shortTone = WriteToneWav(
            caseDirectory, "short.wav", ToneSamples(24000, 0.25, 0.005), 24000);
        string tone = CreatePaddedToneWav(caseDirectory, "tone.wav", 0.5, 0.2, 0.2);
        string workDirectory = Path.Combine(caseDirectory, "work");
        string destination = Path.Combine(caseDirectory, "000100.opus.working.tmp");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                destination,
                [silence, shortTone, tone],
                workDirectory,
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000100",
                TrackNumber: 1)
            {
                GapAfterSourceMs = [180, 180, 0],
                TrimChunkEdges = true,
            },
            CancellationToken.None);

        Assert.InRange(part.DurationSeconds, 0.75, 0.95);
        ProbePaths(destination, part, "000100", "1");

        string silentOnly = Path.Combine(caseDirectory, "000101.opus.working.tmp");
        EncodedPart silentPart = encoder.Encode(
            new PartEncodingRequest(
                silentOnly,
                [silence],
                workDirectory,
                NominalBitrateBps: 48000,
                CompressionLevel: 7,
                Title: "000101",
                TrackNumber: 2)
            {
                GapAfterSourceMs = [180],
                TrimChunkEdges = true,
            },
            CancellationToken.None);

        Assert.InRange(silentPart.DurationSeconds, 0.15, 0.22);
        ProbePaths(silentOnly, silentPart, "000101", "2");
    }

    private static string CreatePaddedToneWav(
        string directory,
        string name,
        double toneSeconds,
        double leadSilenceSeconds,
        double trailSilenceSeconds)
    {
        const int rate = 24000;
        int lead = (int)Math.Round(rate * leadSilenceSeconds);
        int toneCount = (int)Math.Round(rate * toneSeconds);
        int trail = (int)Math.Round(rate * trailSilenceSeconds);
        var samples = new short[lead + toneCount + trail];
        for (int index = 0; index < toneCount; index++)
        {
            samples[lead + index] = (short)Math.Round(
                0.25 * 32767.0 * Math.Sin(2.0 * Math.PI * 440.0 * index / rate));
        }
        return WriteToneWav(directory, name, samples, rate);
    }

    private static short[] ToneSamples(int sampleRateHz, double amplitude, double seconds = 1.0)
    {
        int count = (int)Math.Round(sampleRateHz * seconds);
        var samples = new short[count];
        for (int index = 0; index < count; index++)
        {
            samples[index] = (short)Math.Round(
                amplitude * 32767.0 * Math.Sin(2.0 * Math.PI * 1000.0 * index / sampleRateHz));
        }
        return samples;
    }

    private static string WriteToneWav(string directory, string name, short[] samples, int sampleRateHz)
    {
        string path = Path.Combine(directory, name);
        int dataBytes = samples.Length * sizeof(short);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRateHz);
        writer.Write(sampleRateHz * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (short sample in samples)
            writer.Write(sample);
        return path;
    }

    private static short[] DecodePcm16(string path, int sampleRateHz)
    {
        using var process = new ToolProcess();
        ToolBytesResult result = process.RunBinary(
            FfmpegFixture.Tools.FfmpegPath,
            [
                "-hide_banner", "-nostdin", "-v", "error",
                "-i", path,
                "-f", "s16le", "-ac", "1",
                "-ar", sampleRateHz.ToString(CultureInfo.InvariantCulture),
                "-",
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        short[] samples = new short[result.StandardOutput.Length / sizeof(short)];
        Buffer.BlockCopy(result.StandardOutput, 0, samples, 0, samples.Length * sizeof(short));
        return samples;
    }

    private static string CreateNativeChunk(string directory, string name, string title, double? seconds = null)
    {
        string destination = Path.Combine(directory, name);
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-i", FfmpegFixture.FixtureWav,
            "-c:a", "libmp3lame", "-b:a", "96k", "-ar", "24000", "-ac", "1",
        };
        if (seconds is { } duration)
        {
            arguments.Add("-t");
            arguments.Add(duration.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (title.Length > 0)
        {
            arguments.Add("-metadata");
            arguments.Add("title=" + title);
        }
        arguments.Add(destination);
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath, arguments, directory, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static string CreateWavChunk(string directory, string name, double? seconds = null)
    {
        string destination = Path.Combine(directory, name);
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-i", FfmpegFixture.FixtureWav,
            "-c:a", "pcm_s16le",
        };
        if (seconds is { } duration)
        {
            arguments.Add("-t");
            arguments.Add(duration.ToString("0.###", CultureInfo.InvariantCulture));
        }
        arguments.Add(destination);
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

    private static void ProbePaths(string partPath, EncodedPart expected, string expectedTitle, string expectedTrack)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner", "-v", "error",
                "-show_entries", "stream=codec_name,channels,sample_rate,duration:stream_tags",
                "-show_entries", "format=format_name",
                "-of", "json", partPath,
            ],
            Path.GetDirectoryName(partPath)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement stream = document.RootElement.GetProperty("streams")[0];
        Assert.Equal("opus", stream.GetProperty("codec_name").GetString());
        Assert.Equal(1, stream.GetProperty("channels").GetInt32());
        Assert.Equal(48000, int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(expected.DurationSeconds, double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture), 2);
        JsonElement tags = stream.GetProperty("tags");
        Assert.Equal(expectedTitle, tags.GetProperty("title").GetString());
        Assert.Equal(expectedTrack, tags.GetProperty("track").GetString());

        // A part the bundled FFmpeg cannot decode to the end is not a part a player can play.
        ToolRunResult decoded = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", partPath, "-f", "null", "-"],
            Path.GetDirectoryName(partPath)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(decoded.ExitCode == 0, decoded.StandardError);
    }

    private static ProbedInput Probe(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            ["-hide_banner", "-v", "error", "-show_entries", "stream=codec_name,sample_rate,channels", "-of", "json", path],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement stream = document.RootElement.GetProperty("streams")[0];
        return new ProbedInput(
            stream.GetProperty("codec_name").GetString()!,
            int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture),
            stream.GetProperty("channels").GetInt32());
    }

    private sealed record ProbedInput(string Codec, int SampleRate, int Channels);
}

/// <summary>
/// The filter graph and argument vector BundledOpusPartEncoder builds without spawning FFmpeg:
/// a positive seam gap pads its own source inside the graph, so the argument vector carries no
/// lavfi silence input.
/// </summary>
public sealed class BundledOpusPartEncoderGraphTests
{
    private static readonly string[] Sources =
        [@"C:\work\native\chunk-000000.mp3", @"C:\work\native\chunk-000001.mp3"];

    [Fact]
    public void A_positive_gap_pads_its_source_in_the_graph_and_adds_no_lavfi_input()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-gap");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);
        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);

        Assert.Equal(3, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(",apad=pad_dur=0.2[in0];", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("[1:a]", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("apad", lines[1], StringComparison.Ordinal);
        Assert.Equal("[in0][in1]concat=n=2:v=0:a=1[out]", lines[2]);
        Assert.DoesNotContain(arguments, argument => argument.Contains("lavfi", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(arguments, argument => argument.Contains("anullsrc", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, arguments.Count(argument => argument == "-i"));
    }

    [Fact]
    public void A_part_with_no_positive_gap_adds_no_apad_filter()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-no-gap");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [0, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string graph = File.ReadAllText(graphPath);

        Assert.DoesNotContain("apad", graph, StringComparison.Ordinal);
        Assert.Contains("[in0][in1]concat=n=2:v=0:a=1[out]", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void Per_source_gain_inserts_volume_before_apad_and_omits_negligible_gain()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-volume");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            [Sources[0], Sources[1], @"C:\work\native\chunk-000002.wav"],
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0, 0],
            InputGainDb = [3.5, -4.95, 0.04],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(",volume=3.5dB,apad=pad_dur=0.2[in0];", lines[0], StringComparison.Ordinal);
        Assert.True(
            lines[0].IndexOf(",volume=", StringComparison.Ordinal)
                < lines[0].IndexOf(",apad=", StringComparison.Ordinal));
        Assert.StartsWith("[1:a]", lines[1], StringComparison.Ordinal);
        Assert.Contains(",volume=-4.95dB[in1];", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("[2:a]", lines[2], StringComparison.Ordinal);
        Assert.DoesNotContain("volume", lines[2], StringComparison.Ordinal);
        Assert.Equal("[in0][in1][in2]concat=n=3:v=0:a=1[out]", lines[3]);
    }

    private const string EdgeTrimFilter =
        "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
        + "afade=t=in:d=0.01,areverse,"
        + "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
        + "afade=t=in:d=0.01,areverse";

    [Fact]
    public void Per_chunk_trim_and_micro_fades_run_before_volume_and_apad_when_enabled()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-trim");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            [Sources[0], Sources[1], @"C:\work\native\chunk-000002.wav"],
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0, 0],
            InputGainDb = [3.5, -4.95, 0.04],
            TrimChunkEdges = true,
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(
            "," + EdgeTrimFilter + ",volume=3.5dB,apad=pad_dur=0.2,asetpts=N/SR/TB[in0];",
            lines[0],
            StringComparison.Ordinal);
        Assert.True(
            lines[0].IndexOf(",silenceremove=", StringComparison.Ordinal)
                < lines[0].IndexOf(",volume=", StringComparison.Ordinal));
        Assert.True(
            lines[0].IndexOf(",volume=", StringComparison.Ordinal)
                < lines[0].IndexOf(",apad=", StringComparison.Ordinal));
        Assert.Contains("," + EdgeTrimFilter + ",volume=-4.95dB[in1];", lines[1], StringComparison.Ordinal);
        Assert.Contains("," + EdgeTrimFilter + "[in2];", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Per_chunk_trim_and_micro_fades_are_omitted_when_disabled()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-no-trim");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string graph = File.ReadAllText(graphPath);

        Assert.DoesNotContain("silenceremove", graph, StringComparison.Ordinal);
        Assert.DoesNotContain("areverse", graph, StringComparison.Ordinal);
        Assert.DoesNotContain("afade", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_pass_graphs_measure_with_json_and_encode_with_linear_loudnorm()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-two-pass");
        string analysisPath = Path.Combine(directory, "analysis.filtergraph");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            TwoPassLoudnorm = true,
            TargetLoudnessLufs = -17,
            LoudnormPreChainFilter = "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4",
            LoudnormPostChainFilter = "afade=t=in:ss=0:d=0.015",
            ChainFilter = "highpass=f=80,loudnorm=I=-17:LRA=7:TP=-1.0",
        };
        var measurement = new LoudnormMeasurement(-20.5, -2.0, 8.0, -34.2, 0.5);

        BundledOpusPartEncoder.WriteAnalysisFilterGraph(analysisPath, request);
        BundledOpusPartEncoder.WriteLinearFilterGraph(graphPath, request, measurement);

        string analysis = File.ReadAllText(analysisPath).TrimEnd();
        string linear = File.ReadAllText(graphPath).TrimEnd();
        Assert.EndsWith(
            "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4,loudnorm=I=-17:LRA=7:TP=-1.0:print_format=json[out]",
            analysis,
            StringComparison.Ordinal);
        Assert.DoesNotContain("afade", analysis, StringComparison.Ordinal);
        Assert.EndsWith(
            "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4,"
                + "loudnorm=I=-17:LRA=7:TP=-1.0:measured_I=-20.5:measured_TP=-2:measured_LRA=8:"
                + "measured_thresh=-34.2:offset=0.5:linear=true,afade=t=in:ss=0:d=0.015,asetpts=N/SR/TB[out]",
            linear,
            StringComparison.Ordinal);

        List<string> analysisArguments = BundledOpusPartEncoder.AnalysisArguments(request, analysisPath);
        Assert.Equal(["-f", "null", "-"], analysisArguments[^3..]);
        Assert.DoesNotContain("libopus", analysisArguments);
        Assert.DoesNotContain("-c:a", analysisArguments);
        List<string> encodeArguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);
        Assert.True(
            string.Join(' ', encodeArguments.Select(ToolProcess.QuoteArgument)).Length
                > string.Join(' ', analysisArguments.Select(ToolProcess.QuoteArgument)).Length,
            "The pass-2 encode command line must stay longer than the pass-1 analysis command line.");
    }
}
