using System.Text;
using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// A checkpoint frozen before the planner refused unspeakable chunks: resuming it must drop the
/// quote-mark record, keep every committed chunk after the hole, and never hand a provider empty
/// text.
/// </summary>
public sealed partial class ConversionResumeTests
{
    [Fact]
    public async Task Resume_drops_a_frozen_unspeakable_chunk_and_keeps_the_committed_chunks_after_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-unspeakable");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 6);
        string quoteMark = "”";

        // Freeze the shape BookNLP writes for a quote record that spans only its quotation marks.
        JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot);
        JsonArray snapshotChunks = snapshot["chunks"]!.AsArray();
        snapshotChunks[2]!["text"] = quoteMark;
        snapshotChunks[2]!["text_sha256"] = ConversionTestSupport.Sha256Of(Encoding.UTF8.GetBytes(quoteMark));
        ConversionTestSupport.WriteJson(ready.Tree.Snapshot, snapshot);

        // The chunk's audio is gone with its record, while chunks 3..5 stay committed past the hole.
        JsonNode recovery = ConversionTestSupport.ReadNode(ready.Tree.Recovery);
        JsonArray entries = recovery["chunks"]!.AsArray();
        JsonNode dropped = entries.Single(entry => entry!["chunk_index"]!.GetValue<int>() == 2)!;
        entries.Remove(dropped);
        recovery["snapshot_sha256"] =
            ConversionTestSupport.Sha256Of(File.ReadAllBytes(ready.Tree.Snapshot));
        ConversionTestSupport.WriteJson(ready.Tree.Recovery, recovery);
        File.Delete(Path.Combine(ready.Tree.Native, "chunk-000002.mp3"));
        File.Delete(Path.Combine(ready.Tree.Native, "chunk-000002.json"));

        // The provider refuses what ptts refuses, so an unfixed resume fails the field failure.
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> write =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (!request.Text.Any(char.IsLetterOrDigit))
                {
                    throw new TtsFailedException(
                        "ptts.exe exited with code 1: Error: nothing to synthesize: the text is empty",
                        TtsFailureKind.WorkerReported);
                }
                return write(request, settings, cancellation);
            });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(9, reopened.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(4, provider.Requests.Count);
        Assert.All(provider.Requests, request => Assert.True(
            request.Text.Any(char.IsLetterOrDigit),
            $"The resume synthesized '{request.Text}', which no provider can speak."));

        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        string[] ids = final["chunks"]!.AsArray()
            .Select(chunk => chunk!["chunk_id"]!.GetValue<string>())
            .ToArray();
        Assert.Equal(
            ["chunk-000000", "chunk-000001", "chunk-000003", "chunk-000004", "chunk-000005", "chunk-000006", "chunk-000007", "chunk-000008", "chunk-000009"],
            ids);
        Assert.Equal(2, ConversionTestSupport.ExportedParts(ready).Length);
    }
}
