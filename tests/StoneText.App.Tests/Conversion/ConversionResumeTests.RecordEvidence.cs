using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Resuming a conversion whose recovery record no longer carries the evidence a committed chunk
/// needs: a record missing its fingerprint, or naming another format than the file it describes,
/// is repaired instead of reused.
/// </summary>
public sealed partial class ConversionResumeTests
{
    [Fact]
    public async Task Resume_repairs_a_record_with_no_evidence_or_another_format()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-record-evidence");
        // All ten chunks are committed, so only the two damaged records can ask for synthesis.
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 10);
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray entries = recovery["chunks"]!.AsArray();
        entries[0]!["input_fingerprint"] = null;
        entries[1]!["format"]!["container"] = "wav";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        // Both damaged chunks must be synthesized again; a reused one would show no request.
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains(
            provider.Requests,
            request => request.DestinationPath.Contains("chunk-000000", StringComparison.Ordinal));
        Assert.Contains(
            provider.Requests,
            request => request.DestinationPath.Contains("chunk-000001", StringComparison.Ordinal));

        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        Assert.Equal(10, Directory.GetFiles(completedNative, "*.mp3").Length);
        Assert.Equal(10, Directory.GetFiles(completedNative, "*.json").Length);
        Assert.False(Directory.Exists(ready.Tree.Root));

        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        JsonNode[] finalEntries = [.. final["chunks"]!.AsArray().Select(entry => entry!)];
        Assert.All(
            finalEntries,
            entry => Assert.Matches(
                "^[0-9a-f]{64}$", entry["input_fingerprint"]!.GetValue<string>()));
        Assert.Equal(
            "mp3",
            finalEntries
                .Single(entry => entry["chunk_id"]!.GetValue<string>() == "chunk-000001")["format"]!
                ["container"]!.GetValue<string>());
    }
}
