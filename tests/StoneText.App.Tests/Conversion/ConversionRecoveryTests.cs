using System.Text.Json.Nodes;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The interrupted-conversion recovery seam over real files: launch offers exactly the valid
/// unfinished pair and never auto-resumes, and a pair whose snapshot hash or conversion ids
/// disagree, or whose finalization record contradicts its copies, is never offered.
/// </summary>
public sealed class ConversionRecoveryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task An_interrupted_conversion_is_offered_without_auto_resume_and_blocks_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-offer");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        byte[] snapshotBefore = File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json"));
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);

        ConversionRecoveryOffer? offer = reopened.UnfinishedConversion;
        Assert.NotNull(offer);
        Assert.Equal(ReadyWorkflow.ConversionId, offer.ConversionId);
        Assert.Equal("ready.epub", offer.BookFileName);
        Assert.Equal(ready.Workflow.CurrentImport!.BookStem, offer.BookStem);
        Assert.Equal(2, offer.CommittedChunks);
        Assert.Equal(8, offer.TotalChunks);
        Assert.True(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.CurrentImport);
        Assert.Null(reopened.CurrentAnalysis);
        Assert.Empty(provider.Requests);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json")));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => reopened.Import(ready.EpubPath));
        Assert.Contains("resume", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discard", refused.Message, StringComparison.OrdinalIgnoreCase);

        BookWorkflow restarted = ReadyWorkflow.Open(dataRoot, provider);
        Assert.Equal(offer, restarted.UnfinishedConversion);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json")));
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task An_invalid_pair_or_an_orphan_folder_is_ignored_kept_and_does_not_block_import()
    {
        string referenceCase = WorkPaths.NewCaseDirectory("recovery-invalid-reference");
        ReadyWorkflow reference = await ReadyWorkflow.InterruptAfterCommitsAsync(referenceCase, commits: 2);

        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-invalid");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string workParent = Path.Combine(dataRoot, "work");
        Directory.CreateDirectory(workParent);

        string orphan = Path.Combine(workParent, "orphan");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "snapshot.json"), "{}");
        File.WriteAllText(Path.Combine(orphan, "recovery.json"), "not json");

        string disagreement = Path.Combine(workParent, "33333333-3333-3333-3333-333333333333");
        WorkTreeCapture.CopyDirectory(reference.WorkRoot, disagreement);
        string disagreementSnapshotPath = Path.Combine(disagreement, "snapshot.json");
        JsonNode snapshot = ConversionTestSupport.ReadNode(disagreementSnapshotPath);
        snapshot["conversion_id"] = "33333333-3333-3333-3333-333333333333";
        ConversionTestSupport.WriteJson(disagreementSnapshotPath, snapshot);
        string disagreementRecoveryPath = Path.Combine(disagreement, "recovery.json");
        JsonNode recovery = ConversionTestSupport.ReadNode(disagreementRecoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(disagreementSnapshotPath));
        ConversionTestSupport.WriteJson(disagreementRecoveryPath, recovery);

        BookWorkflow reopened = ReadyWorkflow.Open(
            dataRoot,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.UnfinishedConversion);
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.True(File.Exists(Path.Combine(orphan, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "recovery.json")));

        ImportResult imported = reopened.Import(reference.EpubPath);
        Assert.NotNull(imported);
        Assert.True(File.Exists(Path.Combine(orphan, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "snapshot.json")));
    }

    [Fact]
    public async Task A_work_tree_without_a_pair_is_not_offered_and_does_not_block_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-precheckpoint");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        string workRoot = ready.WorkRoot;
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.UnfinishedConversion);
        Assert.False(reopened.HasUnfinishedConversion);
        ImportResult imported = reopened.Import(ready.EpubPath);
        Assert.NotNull(imported);
        Assert.True(Directory.Exists(workRoot));
    }

    [Fact]
    public async Task A_pair_whose_snapshot_hash_or_conversion_ids_disagree_is_not_offered()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-disagreement");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string recoveryPath = Path.Combine(ready.WorkRoot, "recovery.json");
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = new string('0', 64);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongHash = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongHash.UnfinishedConversion);
        Assert.False(wrongHash.HasUnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["conversion_id"] = "99999999-9999-9999-9999-999999999999";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongId = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongId.UnfinishedConversion);
        Assert.False(wrongId.HasUnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.NotNull(restored.UnfinishedConversion);
    }

    [Fact]
    public async Task A_finalization_record_that_contradicts_its_copies_is_not_offered()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-finalization-contradiction");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, RecoveryTestSupport.IdleProvider());
        // The run completes and removes its tree; the finalized pair and the snapshot are
        // captured at the report and rewritten into a recreated work folder, so the only thing
        // under test is the record's own consistency.
        using WorkTreeCapture capture = await FinalizedConversion.RetainAsync(ready);
        string dataRoot = ready.DataRoot;
        string recoveryPath = Path.Combine(ready.WorkRoot, "recovery.json");
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        Assert.True(File.Exists(Path.Combine(ready.WorkRoot, "snapshot.json")));

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["finalize_complete"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow contradicted = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(contradicted.UnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["audio_metadata_path"] = $"books/elsewhere/{folder}.json";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongPath = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongPath.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["content_sha256"] = "";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow noHash = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(noHash.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["cleanup_pending"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow cleanupDone = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(cleanupDone.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.NotNull(restored.UnfinishedConversion);
    }

}
