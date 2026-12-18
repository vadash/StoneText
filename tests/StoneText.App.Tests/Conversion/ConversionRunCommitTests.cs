using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The synthesis commit seam: a committed callback failure happens after the native audio, record,
/// and recovery entry are already consistent, so the run reports the failure without rolling back
/// the committed chunk.
/// </summary>
public sealed class ConversionRunCommitTests
{
    [Fact]
    public async Task A_committed_callback_that_throws_fails_the_run_without_undoing_the_commit()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("run-commit-callback");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        const string conversionId = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f";
        ConversionWorkTree tree = new ConversionWorkspace(dataRoot).CreateConversionTree(conversionId);
        SynthesisChunk chunk = ChapterPartPlannerTests.Chunk(0, 0, 100);
        var chunks = new[] { chunk };
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor("voice-narrator"),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var registry = new TtsProviderRegistry([provider]);
        SynthesisIdentity identity = SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal) { [EdgeProvider.ProviderId] = "fixture-catalog-1" },
            registry,
            [EdgeProvider.ProviderId]);
        var voices = new Dictionary<string, VoiceReference>(StringComparer.Ordinal)
        {
            ["narrator"] = new VoiceReference(EdgeProvider.ProviderId, "voice-narrator"),
        };
        var recovery = new ConversionRecoveryLedger(tree.Recovery, conversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var run = new ConversionRun(
            registry,
            chunks,
            [],
            voices,
            new FallbackPlan(new Dictionary<string, VoiceReference>(StringComparer.Ordinal)),
            tree,
            recovery,
            identity,
            _ => identity,
            cancellation,
            committed: _ => throw new InvalidOperationException("The commit observer failed."));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(() => run.RunAsync());

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Contains("commit observer failed", failure.Reason, StringComparison.OrdinalIgnoreCase);

        string audioPath = tree.NativeAudio("chunk-000000", "mp3");
        string recordPath = tree.NativeRecord("chunk-000000");
        Assert.True(File.Exists(audioPath));
        Assert.True(File.Exists(recordPath));
        Assert.Empty(Directory.GetFiles(tree.Native, "*.tmp"));
        using JsonDocument recoveryDocument = JsonDocument.Parse(File.ReadAllBytes(tree.Recovery));
        JsonElement recorded = Assert.Single(recoveryDocument.RootElement.GetProperty("chunks").EnumerateArray());
        string contentHash = ConversionTestSupport.Sha256OfFile(audioPath);
        Assert.Equal("chunk-000000", recorded.GetProperty("chunk_id").GetString());
        Assert.Equal(contentHash, recorded.GetProperty("content_sha256").GetString());
        using JsonDocument recordDocument = JsonDocument.Parse(File.ReadAllBytes(recordPath));
        Assert.Equal(
            contentHash,
            recordDocument.RootElement.GetProperty("chunk").GetProperty("content_sha256").GetString());
        JsonElement recordedFailure = recoveryDocument.RootElement.GetProperty("failure");
        Assert.Equal("synthesis", recordedFailure.GetProperty("stage").GetString());
        Assert.Contains(
            "commit observer failed",
            recordedFailure.GetProperty("reason").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }
}
