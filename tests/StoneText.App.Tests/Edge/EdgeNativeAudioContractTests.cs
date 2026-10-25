using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// The native-audio fixture modes over the real worker protocol: the provider declares the pinned
/// MP3 profile and the file really carries 24 kHz mono 96 kbps frames; the empty and partial
/// modes reply with a declared duration while the file holds no acceptable audio, and the
/// conversion seam turns exactly those into typed synthesis failures.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeNativeAudioContractTests
{
    private static EdgeSynthesisRequest Request(EdgeProviderOptions options) => new(
        new VoiceReference(EdgeProvider.ProviderId, "en-US-AriaNeural"),
        "Hello.",
        Path.Combine(options.WorkingDirectory, "chunk.mp3"));

    private static EdgeProviderOptions Options(string mode) => EdgeCatalogTests.Options(mode) with
    {
        HandshakeTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(45),
    };

    [Fact]
    public void The_native_mode_reports_the_pinned_profile_and_the_file_measures_as_native_audio()
    {
        EdgeProviderOptions options = Options("synthesize-mp3");
        var provider = new EdgeProvider(options);
        EdgeSynthesisRequest request = Request(options);

        EdgeSynthesisResult result = provider.Synthesize(request, EdgeSynthesisSettings.Default, CancellationToken.None);

        Assert.Equal("mp3", result.Container);
        Assert.Equal(24000, result.SampleRateHz);
        Assert.Equal(1, result.Channels);
        Assert.Equal(96000, result.TargetBitrateBps);
        Assert.Equal(63 * 576 / 24000.0, result.DurationSeconds, 6);
        NativeMp3Info info = NativeMp3Audio.Measure(request.DestinationPath);
        Assert.Equal(63, info.Frames);
        Assert.Equal(1.512, info.DurationSeconds, 6);
    }

    [Fact]
    public void The_empty_mode_declares_a_duration_but_its_file_holds_no_audio()
    {
        EdgeProviderOptions options = Options("synthesize-empty");
        var provider = new EdgeProvider(options);
        EdgeSynthesisRequest request = Request(options);

        EdgeSynthesisResult result = provider.Synthesize(request, EdgeSynthesisSettings.Default, CancellationToken.None);

        Assert.True(result.DurationSeconds > 0);
        Assert.Equal(0, new FileInfo(request.DestinationPath).Length);
        Assert.Null(NativeMp3Audio.TryMeasure(request.DestinationPath, out string? reason));
        Assert.Contains("frame", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_partial_mode_declares_a_duration_but_its_file_is_rejected_as_partial()
    {
        EdgeProviderOptions options = Options("synthesize-partial");
        var provider = new EdgeProvider(options);
        EdgeSynthesisRequest request = Request(options);

        EdgeSynthesisResult result = provider.Synthesize(request, EdgeSynthesisSettings.Default, CancellationToken.None);

        Assert.True(result.DurationSeconds > 0);
        Assert.Null(NativeMp3Audio.TryMeasure(request.DestinationPath, out string? reason));
        Assert.Contains("trailing", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("synthesize-empty")]
    [InlineData("synthesize-partial")]
    public async Task An_unusable_native_file_is_a_typed_synthesis_failure_at_the_conversion_seam(string mode)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"edge-native-{mode}");
        var routed = new RoutedProvider(
            new EdgeProvider(Options("catalog-ok")),
            new EdgeProvider(Options(mode)));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            routed,
            requestedConcurrency: 1,
            voiceIds: RealFixtureVoice);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ConversionStatus.Phase);
        string native = Path.Combine(ready.WorkRoot, "native");
        Assert.Empty(Directory.GetFiles(native, "*.mp3"));
        Assert.Empty(Directory.GetFiles(native, "*.json"));
    }

    private static string RealFixtureVoice(CastRole role) => role.Kind switch
    {
        CastRoleKind.Narrator => "en-US-AriaNeural",
        CastRoleKind.UnknownSpeaker => "en-GB-RyanNeural",
        _ => "en-AU-NatashaNeural",
    };
}
