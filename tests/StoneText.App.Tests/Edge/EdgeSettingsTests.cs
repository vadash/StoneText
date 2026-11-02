using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// v1 supports provider defaults only: any non-default setting is a typed invalid request
/// rejected before any worker starts — never ignored, never translated into an invented
/// equivalent. Valid requests synthesize through the real fixture worker.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeSettingsTests
{
    private static TtsSynthesisRequest Request(EdgeProviderOptions options) => new(
        new VoiceReference("edge", "en-US-AriaNeural"),
        "Hello.",
        Path.Combine(options.WorkingDirectory, "chunk.mp3"));

    [Fact]
    public void Non_default_settings_are_rejected_as_invalid_requests()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        // A missing interpreter would fail the run with a spawn failure; the typed invalid
        // request below therefore proves rejection happens before any worker starts.
        options = options with { PythonExecutable = Path.Combine(options.WorkingDirectory, "absent", "python.exe") };
        var provider = new EdgeProvider(options);
        var settings = new TtsSynthesisSettings { Rate = "+10%" };

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(Request(options), settings, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Foreign_voice_references_are_rejected_as_invalid_requests()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("other-provider", "some-voice"), "Hello.", Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_chunks_are_rejected_as_invalid_requests(string text)
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("edge", "en-US-AriaNeural"), text, Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Chunks_beyond_the_limit_are_rejected_as_invalid_requests()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("edge", "en-US-AriaNeural"),
            new string('a', EdgeProvider.ChunkLimitCharacters + 1),
            Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Chunks_within_the_scalar_limit_are_accepted_even_when_their_utf16_length_exceeds_it()
    {
        // 2,000 astral characters are 8,000 UTF-16 code units but exactly the policy's 2,000
        // Unicode characters; counting UTF-16 units here would reject valid text.
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("edge", "en-US-AriaNeural"),
            string.Concat(Enumerable.Repeat("🌻", EdgeProvider.ChunkLimitCharacters)),
            Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsSynthesisResult result = provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None);

        Assert.Equal(1.5, result.DurationSeconds);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(16)]
    public void Describe_reports_the_configured_width_without_a_cap(int configured)
    {
        var provider = new EdgeProvider(
            EdgeCatalogTests.Options($"describe-{configured}") with { ConfiguredConcurrency = configured });

        Assert.Equal(configured, provider.Describe().UsableConcurrency);
    }

    [Fact]
    public void Default_settings_synthesize_over_real_ipc_and_declare_the_native_format()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        var provider = new EdgeProvider(options);
        var request = Request(options);

        TtsSynthesisResult result = provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None);

        Assert.Equal("edge", result.Voice.Provider);
        Assert.Equal("en-US-AriaNeural", result.Voice.VoiceId);
        Assert.Equal(request.DestinationPath, result.OutputPath);
        Assert.Equal("mp3", result.Format.Container);
        Assert.Equal(24000, result.Format.SampleRateHz);
        Assert.Equal(1, result.Format.Channels);
        Assert.Equal(96000, result.Format.TargetBitrateBps);
        Assert.Equal(1.5, result.DurationSeconds);
        Assert.True(File.Exists(request.DestinationPath));
    }
}
