using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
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
[Trait("Tier", "Integration")]
public sealed class EdgeNativeAudioContractTests
{
    private static TtsSynthesisRequest Request(EdgeProviderOptions options) => new(
        new VoiceReference(EdgeProvider.ProviderId, "en-US-AriaNeural"),
        "Hello.",
        Path.Combine(options.WorkingDirectory, "chunk.mp3"));

    [Fact]
    public void The_native_mode_reports_the_pinned_profile_and_the_file_measures_as_native_audio()
    {
        EdgeProviderOptions options = EdgeFixtureSupport.Options("synthesize-mp3");
        using var provider = new EdgeProvider(options);
        TtsSynthesisRequest request = Request(options);

        TtsSynthesisResult result = provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None);

        Assert.Equal("edge", result.Voice.Provider);
        Assert.Equal("en-US-AriaNeural", result.Voice.VoiceId);
        Assert.Equal(request.DestinationPath, result.OutputPath);

        Assert.Equal("mp3", result.Format.Container);
        Assert.Equal(24000, result.Format.SampleRateHz);
        Assert.Equal(1, result.Format.Channels);
        Assert.Equal(96000, result.Format.TargetBitrateBps);
        Assert.Equal("mp3/24000hz/mono/96000bps", result.Format.Profile);
        Assert.Equal(63 * 576 / 24000.0, result.DurationSeconds, 6);
        NativeAudioInfo info = NativeMp3Audio.Measure(request.DestinationPath, result.Format);
        Assert.Equal(1.512, info.DurationSeconds, 6);
        Assert.Equal(96000, info.TargetBitrateBps);
    }

    [Fact]
    public void The_empty_mode_declares_a_duration_but_its_file_holds_no_audio()
    {
        EdgeProviderOptions options = EdgeFixtureSupport.Options("synthesize-empty");
        using var provider = new EdgeProvider(options);
        TtsSynthesisRequest request = Request(options);

        TtsSynthesisResult result = provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None);

        Assert.True(result.DurationSeconds > 0);
        Assert.Equal(0, new FileInfo(request.DestinationPath).Length);
        Assert.Null(NativeMp3Audio.TryMeasure(request.DestinationPath, result.Format, out string? reason));
        Assert.Contains("frame", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_partial_mode_declares_a_duration_but_its_file_is_rejected_as_partial()
    {
        EdgeProviderOptions options = EdgeFixtureSupport.Options("synthesize-partial");
        using var provider = new EdgeProvider(options);
        TtsSynthesisRequest request = Request(options);

        TtsSynthesisResult result = provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None);

        Assert.True(result.DurationSeconds > 0);
        Assert.Null(NativeMp3Audio.TryMeasure(request.DestinationPath, result.Format, out string? reason));
        Assert.Contains("trailing", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("synthesize-empty")]
    [InlineData("synthesize-partial")]
    public async Task An_unusable_native_file_is_a_typed_synthesis_failure_at_the_conversion_seam(string mode)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"edge-native-{mode}");
        using var catalogProvider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"));
        using var synthProvider = new EdgeProvider(EdgeFixtureSupport.Options(mode));
        var routed = new RoutedProvider(
            catalogProvider,
            synthProvider,
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            routed,
            requestedConcurrency: 1,
            voiceIds: EdgeFixtureSupport.VoiceFor);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        string native = ready.Tree.Native;
        Assert.Empty(Directory.GetFiles(native, "*.mp3"));
        Assert.Empty(Directory.GetFiles(native, "*.json"));
    }
}
