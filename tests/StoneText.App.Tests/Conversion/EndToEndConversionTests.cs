using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The real Start-converting path: a real fixture EPUB, a canned analysis, the real Edge provider
/// over the fixture workers, and real files on disk. Every planned chunk commits native audio,
/// its per-chunk record, and the recovery entry, and the conversion needs neither the source
/// EPUB nor the analysis files once it has started.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EndToEndConversionTests
{
    [Fact]
    public async Task Converting_the_fixture_book_commits_native_audio_records_and_recovery()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-end-to-end");
        var routed = new RoutedProvider(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("synthesize-mp3")));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, routed, voiceIds: RealFixtureVoice);
        BookWorkflow workflow = ready.Workflow;

        // The conversion must run from its frozen checkpoint: neither the EPUB nor the analysis
        // files exist when it starts.
        File.Delete(ready.EpubPath);
        Directory.Delete(Path.Combine(ready.WorkRoot, "analysis"), recursive: true);

        await workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.SynthesisComplete, workflow.ConversionStatus.Phase);
        Assert.Equal(8, workflow.ConversionStatus.CompletedChunks);
        Assert.Equal(8, workflow.ConversionStatus.TotalChunks);
        Assert.True(workflow.IsConversionStarted);

        string native = Path.Combine(ready.WorkRoot, "native");
        string[] audioFiles = Directory.GetFiles(native, "*.mp3");
        Assert.Equal(8, audioFiles.Length);
        Assert.All(audioFiles, path => Assert.Equal(63, NativeMp3Audio.Measure(path).Frames));
        Assert.Equal(8, Directory.GetFiles(native, "*.json").Length);
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));

        using JsonDocument snapshot = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json")));
        Assert.Equal(8, snapshot.RootElement.GetProperty("chunks").GetArrayLength());
        Assert.Equal("fixture-edge-tts 1.0", snapshot.RootElement.GetProperty("revisions").GetProperty("package").GetString());

        using JsonDocument recovery = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(ready.WorkRoot, "recovery.json")));
        JsonElement root = recovery.RootElement;
        Assert.Equal("tts", root.GetProperty("phase").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("failure").ValueKind);
        JsonElement[] chunks = root.GetProperty("chunks").EnumerateArray().ToArray();
        Assert.Equal(8, chunks.Length);
        Assert.Equal(1.512, chunks[0].GetProperty("duration_seconds").GetDouble(), 6);
        string committedAudio = Path.Combine(native, "chunk-000000.mp3");
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(committedAudio))),
            chunks[0].GetProperty("content_sha256").GetString());
    }

    /// <summary>The fixture operations finish in about a second; tight budgets turn a wedged
    /// worker into a fast typed failure instead of a hang.</summary>
    private static EdgeProviderOptions FixtureOptions(string mode) => EdgeCatalogTests.Options(mode) with
    {
        HandshakeTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(45),
    };

    private static string RealFixtureVoice(CastRole role) => role.Kind switch
    {
        CastRoleKind.Narrator => "en-US-AriaNeural",
        CastRoleKind.UnknownSpeaker => "en-GB-RyanNeural",
        _ => "en-AU-NatashaNeural",
    };
}
