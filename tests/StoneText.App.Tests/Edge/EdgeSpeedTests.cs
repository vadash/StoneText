using System.Text.Json;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Per-role speed at the Edge seam: a factor in 0.85..1.25 becomes the worker's percent rate,
/// the description declares both control words, an out-of-range factor is a typed invalid
/// request before any worker starts, and the known child personas catalog as age child.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class EdgeSpeedTests
{
    [Fact]
    public void The_synthesize_request_carries_the_percent_rate_only_when_set()
    {
        using JsonDocument absent = JsonDocument.Parse(
            EdgeProtocol.SynthesizeRequest("id", "en-US-AriaNeural", "Hello.", "dest.mp3"));
        Assert.False(absent.RootElement.TryGetProperty("rate", out _));

        using JsonDocument present = JsonDocument.Parse(
            EdgeProtocol.SynthesizeRequest("id", "en-US-AriaNeural", "Hello.", "dest.mp3", "+10%"));
        Assert.Equal("+10%", present.RootElement.GetProperty("rate").GetString());
    }

    [Fact]
    public void Describe_declares_rate_and_speed_controls()
    {
        using var provider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"));

        Assert.Contains("rate", provider.Describe().SupportedControls);
        Assert.Contains("speed", provider.Describe().SupportedControls);
    }

    [Fact]
    public void An_out_of_range_speed_is_rejected_before_any_worker_starts()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        options = options with { PythonExecutable = Path.Combine(options.WorkingDirectory, "absent", "python.exe") };
        using var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("edge", "en-US-AriaNeural"),
            "Hello.",
            Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, new TtsSynthesisSettings { Speed = 1.30 }, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void A_valid_speed_synthesizes_through_the_fixture_worker()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("synthesize-ok");
        using var provider = new EdgeProvider(options);
        var request = new TtsSynthesisRequest(
            new VoiceReference("edge", "en-US-AriaNeural"),
            "Hello.",
            Path.Combine(options.WorkingDirectory, "chunk.mp3"));

        TtsSynthesisResult result = provider.Synthesize(
            request, new TtsSynthesisSettings { Speed = 1.10 }, CancellationToken.None);

        Assert.Equal(request.Voice, result.Voice);
        Assert.True(File.Exists(result.OutputPath));
    }

    [Theory]
    [InlineData("en-US-AnaNeural", VoiceAge.Child)]
    [InlineData("en-GB-MaisieNeural", VoiceAge.Child)]
    [InlineData("en-US-AriaNeural", VoiceAge.Unknown)]
    public void Known_child_personas_catalog_as_child(string voiceId, VoiceAge expected) =>
        Assert.Equal(expected, EdgeProvider.AgeOf(voiceId));
}
