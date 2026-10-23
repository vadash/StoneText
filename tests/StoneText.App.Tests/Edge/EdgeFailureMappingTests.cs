using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Every provider-domain failure category surfaces as the correct typed category with the
/// provider id and the native reason preserved; package exception text never becomes the
/// contract, and failed or empty synthesis commits no output.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeFailureMappingTests
{
    public static TheoryData<string, TtsFailureCategory, string> FailureModes => new()
    {
        { "fail-provider-unavailable", TtsFailureCategory.ProviderUnavailable, "wss handshake to the service was refused" },
        { "fail-voice-unusable", TtsFailureCategory.VoiceUnusable, "rejected voice xx-XX-VoidNeural" },
        { "fail-invalid-request", TtsFailureCategory.InvalidRequest, "refused the request payload" },
        { "fail-synthesis", TtsFailureCategory.Synthesis, "NoAudioReceived" },
        { "fail-local-output", TtsFailureCategory.LocalOutput, "destination path is not writable" },
    };

    [Theory]
    [MemberData(nameof(FailureModes))]
    public void Synthesize_failures_map_onto_typed_categories(string mode, TtsFailureCategory category, string nativeReason)
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options(mode);
        var provider = new EdgeProvider(options);
        string destination = Path.Combine(options.WorkingDirectory, "chunk.mp3");
        var request = new EdgeSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", destination);

        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => provider.Synthesize(request, EdgeSynthesisSettings.Default, CancellationToken.None));

        Assert.Equal(EdgeFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(category, failure.Category);
        Assert.Equal("edge", failure.ProviderId);
        Assert.Contains(nativeReason, failure.Message, StringComparison.Ordinal);
        // The canned native reason is the whole contract: no package traceback, no raw stack.
        Assert.DoesNotContain("Traceback", failure.Message, StringComparison.Ordinal);
        // Partial output is never committed for a failed synthesis.
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".part"));
    }
}
