using System.Globalization;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class AudioChainWholeChainTests
{
    public AudioChainWholeChainTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
    }

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    [Fact]
    public void Whole_chain_shortens_silence_keeps_mono_24k_opus_near_minus_20_lufs_and_chain_off_keeps_the_pre_chain_graph()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("audio-chain");
        string input = BuildSpeechWithSilenceEnds(caseDirectory);
        double inputSeconds = MeasureSeconds(input);
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        var request = new PartEncodingRequest(
            Path.Combine(caseDirectory, "part.opus"),
            [input],
            Path.Combine(caseDirectory, "work"),
            48000,
            7,
            "000100",
            1)
        {
            TrimChunkEdges = ChainOnPolicy().SilenceRemovalEnabled,
        };
        encoder.Encode(request, CancellationToken.None);

        string preChain = EncodeThroughPreChainGraph(caseDirectory, request);
        Assert.Equal(DecodedMd5(preChain), DecodedMd5(request.DestinationPath));

        var chainedRequest = request with
        {
            ChainFilter = StoneText.App.Conversion.AudioChainFilter.Build(ChainOnPolicy()),
        };
        EncodedPart chained = encoder.Encode(chainedRequest, CancellationToken.None);

        Assert.True(File.Exists(request.DestinationPath));
        Assert.True(chained.DurationSeconds < inputSeconds);
        Assert.True(chained.DurationSeconds > inputSeconds - 1.6);
        AssertDecodes(request.DestinationPath);
        ProbedPart part = Probe(request.DestinationPath);
        Assert.Equal("opus", part.Codec);
        Assert.Equal(1, part.Channels);
        Assert.Equal(48000, part.SampleRate);
        double loudness = MeasureIntegratedLoudness(request.DestinationPath);
        _output.WriteLine($"input={inputSeconds:0.###}s chained={chained.DurationSeconds:0.###}s loudness={loudness:0.0} LUFS");
        Assert.InRange(loudness, -21, -19);
    }

    [Fact]
    public void Whole_chain_keeps_a_mid_part_silence_longer_than_the_trailing_keep()
    {
        // Per-chunk edge trimming removes only the leading and trailing silence of each chunk,
        // never an interior silence, so a 3 s interior silence survives inside one chunk.
        string caseDirectory = WorkPaths.NewCaseDirectory("audio-chain-interior");
        string input = BuildToneSilenceTone(caseDirectory);
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        var request = new PartEncodingRequest(
            Path.Combine(caseDirectory, "part.opus"),
            [input],
            Path.Combine(caseDirectory, "work"),
            48000,
            7,
            "000100",
            1)
        {
            ChainFilter = StoneText.App.Conversion.AudioChainFilter.Build(ChainOnPolicy()),
            TrimChunkEdges = ChainOnPolicy().SilenceRemovalEnabled,
        };
        EncodedPart chained = encoder.Encode(request, CancellationToken.None);

        AssertDecodes(request.DestinationPath);
        Assert.InRange(chained.DurationSeconds, 6.5, 7.5);
    }

    [Fact]
    public void Two_pass_linear_loudnorm_targets_minus_17_lufs_and_bounds_true_peak()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("audio-chain-two-pass");
        string input = BuildSpeechLikeSource(caseDirectory);
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        var request = new PartEncodingRequest(
            Path.Combine(caseDirectory, "part.opus"),
            [input],
            Path.Combine(caseDirectory, "work"),
            48000,
            7,
            "000100",
            1)
        {
            ChainFilter = AudioChainFilter.Build(policy),
            TwoPassLoudnorm = true,
            LoudnormPreChainFilter = AudioChainFilter.BuildBeforeNormalize(policy),
            LoudnormPostChainFilter = AudioChainFilter.BuildAfterNormalize(policy),
            TargetLoudnessLufs = policy.TargetLoudnessLufs,
            TrimChunkEdges = policy.SilenceRemovalEnabled,
        };
        EncodedPart encoded = encoder.Encode(request, CancellationToken.None);

        Assert.True(encoded.DurationSeconds > 5.0);
        AssertDecodes(request.DestinationPath);
        LoudnessProbe measured = MeasureLoudnorm(request.DestinationPath);
        _output.WriteLine(
            $"two-pass linear loudness={measured.IntegratedLufs:0.00} LUFS truePeak={measured.TruePeakDbtp:0.00} dBTP");
        Assert.InRange(measured.IntegratedLufs, -18.0, -16.0);
        Assert.True(
            measured.TruePeakDbtp <= -1.0,
            $"true peak {measured.TruePeakDbtp:0.00} dBTP exceeds the -1.0 dBTP target.");
    }

    [Fact]
    public void Two_pass_loudnorm_on_pure_silence_falls_back_and_encodes_cleanly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("audio-chain-two-pass-silence");
        string silence = BuildSilenceSource(caseDirectory);
        OutputPolicy policy = OutputPolicy.Create(48000, 7, 200, 600);
        string workDirectory = Path.Combine(caseDirectory, "work");
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        var request = new PartEncodingRequest(
            Path.Combine(caseDirectory, "part.opus"),
            [silence],
            workDirectory,
            48000,
            7,
            "000100",
            1)
        {
            ChainFilter = AudioChainFilter.Build(policy),
            TwoPassLoudnorm = true,
            LoudnormPreChainFilter = AudioChainFilter.BuildBeforeNormalize(policy),
            LoudnormPostChainFilter = AudioChainFilter.BuildAfterNormalize(policy),
            TargetLoudnessLufs = policy.TargetLoudnessLufs,
            TrimChunkEdges = false,
        };
        EncodedPart encoded = encoder.Encode(request, CancellationToken.None);

        Assert.True(encoded.DurationSeconds > 0.5);
        AssertDecodes(request.DestinationPath);
        Assert.Empty(Directory.GetFiles(workDirectory));
    }

    private static StoneText.App.Conversion.OutputPolicy ChainOnPolicy() =>
        new(
            StoneText.App.Conversion.OutputPolicy.OpusContainer,
            StoneText.App.Conversion.OutputPolicy.VbrRateControl,
            StoneText.App.Conversion.OutputPolicy.MonoChannels,
            48000,
            7,
            200,
            600,
            StoneText.App.Conversion.OutputPolicy.NumericNamingScheme,
            StoneText.App.Conversion.OutputPolicy.NumericNamingWidth,
            StoneText.App.Conversion.OutputPolicy.NamingChapterStep,
            true,
            true,
            true,
            true,
            true,
            true);

    private static string BuildSpeechLikeSource(string directory)
    {
        string speech = Path.Combine(directory, "speech-like.wav");
        RunFfmpeg(
            directory,
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-f", "lavfi",
                "-i", "aevalsrc=(0.45+0.35*sin(2*PI*2*t))*(0.18*sin(2*PI*160*t)+0.09*sin(2*PI*320*t)+0.04*sin(2*PI*640*t)):d=6:s=24000",
                "-ac", "1", "-ar", "24000", "-c:a", "pcm_s16le",
                speech,
            ]);
        return speech;
    }

    private static string BuildSilenceSource(string directory)
    {
        string silence = Path.Combine(directory, "silence.wav");
        RunFfmpeg(
            directory,
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-f", "lavfi", "-i", "anullsrc=r=24000:cl=mono",
                "-t", "1", "-ac", "1", "-ar", "24000", "-c:a", "pcm_s16le",
                silence,
            ]);
        return silence;
    }

    private static string BuildSpeechWithSilenceEnds(string directory)
    {
        string speech = Path.Combine(directory, "speech.wav");
        RunFfmpeg(
            directory,
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=660:duration=4",
                "-filter_complex", "aevalsrc=0:d=1[s0];[s0][0:a][1:a]concat=n=3:v=0:a=1,aresample=24000,aformat=sample_fmts=s16:sample_rates=24000:channel_layouts=mono",
                "-c:a", "pcm_s16le",
                speech,
            ]);
        return speech;
    }

    private static string BuildToneSilenceTone(string directory)
    {
        string speech = Path.Combine(directory, "interior.wav");
        RunFfmpeg(
            directory,
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=660:duration=2",
                "-filter_complex", "aevalsrc=0:d=0.5[l];aevalsrc=0:d=3[s];aevalsrc=0:d=0.5[t];[l][0:a][s][1:a][t]concat=n=5:v=0:a=1,aresample=24000,aformat=sample_fmts=s16:sample_rates=24000:channel_layouts=mono",
                "-c:a", "pcm_s16le",
                speech,
            ]);
        return speech;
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

    private static LoudnessProbe MeasureLoudnorm(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            [
                "-hide_banner", "-nostdin", "-nostats", "-v", "info",
                "-i", path,
                "-af", "loudnorm=I=-17:LRA=7:TP=-1.0:print_format=json",
                "-f", "null", "-",
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        int key = result.StandardError.IndexOf("\"input_i\"", StringComparison.Ordinal);
        Assert.True(key >= 0, "The loudnorm scan printed no JSON: " + result.StandardError);
        int open = result.StandardError.LastIndexOf('{', key);
        int close = result.StandardError.IndexOf('}', key);
        using JsonDocument document = JsonDocument.Parse(result.StandardError[open..(close + 1)]);
        return new LoudnessProbe(
            double.Parse(document.RootElement.GetProperty("input_i").GetString()!, CultureInfo.InvariantCulture),
            double.Parse(document.RootElement.GetProperty("input_tp").GetString()!, CultureInfo.InvariantCulture));
    }

    private static double MeasureIntegratedLoudness(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "info", "-i", path, "-af", "ebur128=peak=true:framelog=quiet", "-f", "null", "-"],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        foreach (string line in result.StandardError.Split('\n'))
        {
            int marker = line.IndexOf("I:", StringComparison.Ordinal);
            if (marker < 0)
                continue;
            string value = line[(marker + 2)..].Trim().Split(' ')[0];
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double loudness))
                return loudness;
        }
        Assert.Fail("The ebur128 scan reported no integrated loudness.");
        return double.NaN;
    }

    private static void RunFfmpeg(string directory, IReadOnlyList<string> arguments)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath, arguments, directory, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
    }

    private static void AssertDecodes(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult decoded = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "null", "-"],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(decoded.ExitCode == 0, decoded.StandardError);
    }

    private static ProbedPart Probe(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner", "-v", "error",
                "-show_entries", "stream=codec_name,channels,sample_rate",
                "-show_entries", "format=format_name",
                "-of", "json", path,
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement stream = document.RootElement.GetProperty("streams")[0];
        JsonElement format = document.RootElement.GetProperty("format");
        return new ProbedPart(
            format.GetProperty("format_name").GetString()!,
            stream.GetProperty("codec_name").GetString()!,
            int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture),
            stream.GetProperty("channels").GetInt32());
    }

    /// <summary>
    /// Encodes the part through the encoder's own chain-less filter graph and the argument vector
    /// production spawns, so the helper never restates the graph. The Ogg muxer stamps a random
    /// stream serial into every file, so two encodes never match byte for byte. The decoded stream
    /// is the comparable evidence that a chain-off part still takes this graph.
    /// </summary>
    private static string EncodeThroughPreChainGraph(string directory, PartEncodingRequest request)
    {
        string destination = Path.Combine(directory, "pre-chain.opus");
        PartEncodingRequest chainless = request with { DestinationPath = destination, ChainFilter = "" };
        string graphPath = BundledOpusPartEncoder.FilterGraphPath(directory, destination, "pre");
        BundledOpusPartEncoder.WriteFilterGraph(graphPath, chainless);
        RunFfmpeg(directory, BundledOpusPartEncoder.EncodeArguments(chainless, graphPath));
        return destination;
    }

    private static string DecodedMd5(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "md5", "-"],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput.Trim();
    }

    private sealed record LoudnessProbe(double IntegratedLufs, double TruePeakDbtp);

    private sealed record ProbedPart(string Container, string Codec, int SampleRate, int Channels);
}
