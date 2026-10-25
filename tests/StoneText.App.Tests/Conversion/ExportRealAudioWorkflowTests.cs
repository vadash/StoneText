using System.Globalization;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The real export workflow over the bundled FFmpeg: committed 24 kHz native MP3 chunks from the
/// frozen snapshot become inspectable Ogg Opus parts on Windows. Every property asserted here is
/// read back from the produced files with the bundled FFprobe/FFmpeg — container, codec, mono,
/// numeric title and track number, no inherited source metadata, and a measured duration
/// consistent with the parts' member chunks — never from the encoder's own claims.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class ExportRealAudioWorkflowTests
{
    [Fact]
    public async Task Real_native_chunks_export_into_probe_verified_ogg_opus_parts_with_numeric_tags()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-real-audio");
        string nativeMp3 = CreateNativeMp3(caseDirectory);
        double chunkDuration = NativeMp3Audio.Measure(nativeMp3).DurationSeconds;
        byte[] nativeBytes = File.ReadAllBytes(nativeMp3);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, nativeBytes);
            return new EdgeSynthesisResult(
                request.Voice,
                request.DestinationPath,
                EdgeProvider.OutputContainer,
                EdgeProvider.OutputSampleRateHz,
                EdgeProvider.OutputChannels,
                EdgeProvider.OutputTargetBitrateBps,
                chunkDuration);
        });
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, encoder: encoder);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(3));

        ConversionStatus status = ready.Workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.ExportComplete, status.Phase);
        Assert.Equal(2, status.TotalParts);
        Assert.Equal(2, status.CompletedParts);

        string folder = Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}");
        Assert.Equal(
            ["000100.opus", "000200.opus"],
            Directory.GetFiles(folder, "*.opus").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        using JsonDocument recovery = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(ready.WorkRoot, "recovery.json")));
        var chunkDurations = recovery.RootElement.GetProperty("chunks").EnumerateArray()
            .ToDictionary(
                chunk => chunk.GetProperty("chunk_id").GetString()!,
                chunk => chunk.GetProperty("duration_seconds").GetDouble());
        RecoveryPart[] parts = recovery.RootElement.GetProperty("parts")
            .Deserialize<RecoveryPart[]>(ConversionJson.Options)!;

        foreach ((RecoveryPart part, int expectedTrack) in parts.Select((part, index) => (part, index + 1)))
        {
            string path = Path.Combine(folder, part.FileName);
            ProbedPart probed = Probe(path);
            Assert.Equal("ogg", probed.Container);
            Assert.Equal("opus", probed.Codec);
            Assert.Equal(1, probed.Channels);
            Assert.Equal(48000, probed.SampleRate);
            Assert.True(probed.Duration > 0);
            Assert.Equal(part.FileName[..^".opus".Length], probed.Title);
            Assert.Equal(expectedTrack.ToString(CultureInfo.InvariantCulture), probed.Track);
            Assert.All(probed.Tags.Keys, key => Assert.Contains(key, new[] { "encoder", "title", "track" }));
            Assert.DoesNotContain(probed.Tags.Keys, key => key.Contains("chapter", StringComparison.OrdinalIgnoreCase));

            double expected = part.Inputs.Sum(input => chunkDurations[input.ChunkId]);
            Assert.InRange(probed.Duration, expected - 0.25, expected + 0.25);
            AssertDecodes(path);
            Assert.Equal(part.DurationSeconds, probed.Duration, 2);
            Assert.Equal(expectedTrack, part.TrackNumber);
            Assert.Equal("ogg_opus/vbr/mono/48000bps/level-7/numeric-6-100", part.OutputPolicyIdentity);
            Assert.Equal("opus", part.Format.Codec);
            Assert.Equal(1, part.Format.Channels);
            Assert.Equal(48000, part.Format.NominalBitrateBps);
            Assert.Equal(7, part.Format.CompressionLevel);
        }

        // Native retention: the unfinished conversion keeps every committed chunk, including the
        // chapters whose parts are already exported.
        string native = Path.Combine(ready.WorkRoot, "native");
        Assert.Equal(8, Directory.GetFiles(native, "*.mp3").Length);
        Assert.Equal(8, Directory.GetFiles(native, "*.json").Length);
    }

    private static string CreateNativeMp3(string directory)
    {
        string destination = Path.Combine(directory, "native-source.mp3");
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-i", FfmpegFixture.FixtureWav,
                "-map_metadata", "-1",
                "-c:a", "libmp3lame", "-b:a", "96k", "-ar", "24000", "-ac", "1",
                "-write_xing", "0", "-write_id3v1", "0", "-id3v2_version", "0",
                destination,
            ],
            directory,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static ProbedPart Probe(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner", "-v", "error",
                "-show_entries", "stream=codec_name,channels,sample_rate,duration:stream_tags",
                "-show_entries", "format=format_name",
                "-of", "json",
                path,
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement root = document.RootElement;
        JsonElement stream = root.GetProperty("streams")[0];
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (stream.TryGetProperty("tags", out JsonElement tagElement))
        {
            foreach (JsonProperty property in tagElement.EnumerateObject())
                tags[property.Name] = property.Value.GetString() ?? "";
        }
        return new ProbedPart(
            root.GetProperty("format").GetProperty("format_name").GetString()!,
            stream.GetProperty("codec_name").GetString()!,
            stream.GetProperty("channels").GetInt32(),
            int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture),
            double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture),
            tags.TryGetValue("title", out string? title) ? title : null,
            tags.TryGetValue("track", out string? track) ? track : null,
            tags);
    }

    private static void AssertDecodes(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "null", "-"],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
    }

    private sealed record ProbedPart(
        string Container,
        string Codec,
        int Channels,
        int SampleRate,
        double Duration,
        string? Title,
        string? Track,
        IReadOnlyDictionary<string, string> Tags);
}
