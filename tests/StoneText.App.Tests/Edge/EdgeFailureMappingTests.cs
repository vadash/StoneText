using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Every provider-domain failure category surfaces as the correct typed category with the
/// provider id; package exception text never becomes the contract, and failed or empty
/// synthesis commits no output.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class EdgeFailureMappingTests
{
    public static TheoryData<string, TtsFailureCategory> FailureModes => new()
    {
        { "fail-provider-unavailable", TtsFailureCategory.ProviderUnavailable },
        { "fail-voice-unusable", TtsFailureCategory.VoiceUnusable },
        { "fail-invalid-request", TtsFailureCategory.InvalidRequest },
        { "fail-synthesis", TtsFailureCategory.Synthesis },
        { "fail-local-output", TtsFailureCategory.LocalOutput },
    };

    [Theory]
    [MemberData(nameof(FailureModes))]
    public void Synthesize_failures_map_onto_typed_categories(string mode, TtsFailureCategory category)
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options(mode);
        using var provider = new EdgeProvider(options);
        string destination = Path.Combine(options.WorkingDirectory, "chunk.mp3");
        var request = new TtsSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", destination);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(category, failure.Category);
        // The canned native reason is the whole contract: no package traceback, no raw stack.
        Assert.DoesNotContain("Traceback", failure.Message, StringComparison.Ordinal);
        // Partial output is never committed for a failed synthesis.
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public void Synthesis_failure_preserves_one_native_reason()
    {
        // One minimal containment: the worker's native reason text reaches the visible
        // failure instead of being replaced by generic wording.
        EdgeProviderOptions options = EdgeCatalogTests.Options("fail-synthesis");
        using var provider = new EdgeProvider(options);
        string destination = Path.Combine(options.WorkingDirectory, "chunk.mp3");
        var request = new TtsSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", destination);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
        Assert.Contains("NoAudioReceived", failure.Message, StringComparison.Ordinal);
    }
}
