using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Recovery validation over real work trees: a valid per-chunk record the recovery document has
/// not listed yet is still reused, an invalid record is rejected, and a matching record keeps its
/// bytes and write time.
/// </summary>
public sealed class ConversionRecoveryMergeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_valid_chunk_record_absent_from_recovery_json_is_reused_without_synthesis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-record-merge");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 10);
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray chunks = recovery["chunks"]!.AsArray();
        Assert.Equal(10, chunks.Count);
        chunks.RemoveAt(chunks.Count - 1);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        Assert.True(File.Exists(Path.Combine(ready.Tree.Native, "chunk-000009.json")));

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(provider.Requests);
        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        Assert.Equal(10, final["chunks"]!.AsArray().Count);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task A_mismatched_chunk_record_absent_from_recovery_json_is_rejected()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-record-reject");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 10);
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray chunks = recovery["chunks"]!.AsArray();
        Assert.Equal(10, chunks.Count);
        chunks.RemoveAt(chunks.Count - 1);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        string recordPath = Path.Combine(ready.Tree.Native, "chunk-000009.json");
        JsonNode record = ConversionTestSupport.ReadNode(recordPath);
        record["chunk"]!["content_sha256"] = new string('0', 64);
        ConversionTestSupport.WriteJson(recordPath, record);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Single(provider.Requests);
        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        Assert.Equal(10, final["chunks"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_null_chunk_record_absent_from_recovery_json_is_ignored()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-record-null");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 10);
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray chunks = recovery["chunks"]!.AsArray();
        Assert.Equal(10, chunks.Count);
        chunks.RemoveAt(chunks.Count - 1);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        string recordPath = Path.Combine(ready.Tree.Native, "chunk-000009.json");
        JsonNode record = ConversionTestSupport.ReadNode(recordPath);
        record["chunk"] = JsonNode.Parse("null");
        ConversionTestSupport.WriteJson(recordPath, record);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Single(provider.Requests);
        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        Assert.Equal(10, final["chunks"]!.AsArray().Count);
    }

    [Fact]
    public async Task Resume_leaves_a_byte_identical_chunk_record_untouched()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-record-untouched");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string recordPath = Path.Combine(ready.Tree.Native, "chunk-000000.json");
        byte[] beforeBytes = File.ReadAllBytes(recordPath);
        DateTime stamped = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(recordPath, stamped);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        string captured = Path.Combine(ConversionWorkTree.Open(completed.CopyRoot).Native, "chunk-000000.json");
        Assert.Equal(beforeBytes, File.ReadAllBytes(captured));
        Assert.Equal(stamped, File.GetLastWriteTimeUtc(captured));
    }
}
