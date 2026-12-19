using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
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
        byte[] snapshotBefore = File.ReadAllBytes(ready.Tree.Snapshot);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);

        UnfinishedConversion? offer = reopened.ReadSnapshot().Unfinished;
        Assert.NotNull(offer);
        Assert.Equal(ReadyWorkflow.ConversionId, offer.ConversionId);
        Assert.Equal("ready.epub", offer.BookFileName);
        Assert.Equal(ready.Workflow.ReadSnapshot().Import!.BookStem, offer.BookStem);
        Assert.Equal(2, offer.CommittedChunks);
        Assert.Equal(10, offer.TotalChunks);
        Assert.True(reopened.ReadSnapshot().Unfinished is not null);
        Assert.Null(reopened.ReadSnapshot().Import);
        Assert.Null(reopened.ReadSnapshot().Analysis);
        Assert.Empty(provider.Requests);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(ready.Tree.Snapshot));

        using JsonDocument snapshot = JsonDocument.Parse(snapshotBefore);
        JsonElement[] sections = [.. snapshot.RootElement
            .GetProperty("synthesis")
            .GetProperty("providers")
            .EnumerateArray()];
        Assert.Equal(
            [ScriptedProviderDescriptions.Edge.ProviderId, ScriptedProviderDescriptions.WavProviderId],
            sections.Select(section => section.GetProperty("provider_id").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, sections[0].GetProperty("device").ValueKind);
        Assert.Equal(
            ScriptedProviderDescriptions.EdgeRuntimeRevision,
            sections[0].GetProperty("runtime_revision").GetString());
        Assert.Equal(ScriptedProviderDescriptions.OfflineDevice, sections[1].GetProperty("device").GetString());
        Assert.Equal(
            ScriptedProviderDescriptions.OfflineRuntimeRevision,
            sections[1].GetProperty("runtime_revision").GetString());

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => reopened.Import(ready.EpubPath));
        Assert.Contains("resume", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discard", refused.Message, StringComparison.OrdinalIgnoreCase);

        BookWorkflow restarted = ReadyWorkflow.Open(dataRoot, provider);
        Assert.Equal(offer.Offer, restarted.ReadSnapshot().Unfinished!.Offer);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(ready.Tree.Snapshot));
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
        File.WriteAllText(ConversionWorkTree.Open(orphan).Snapshot, "{}");
        File.WriteAllText(ConversionWorkTree.Open(orphan).Recovery, "not json");

        string disagreement = Path.Combine(workParent, "33333333-3333-3333-3333-333333333333");
        WorkTreeCapture.CopyDirectory(reference.Tree.Root, disagreement);
        string disagreementSnapshotPath = ConversionWorkTree.Open(disagreement).Snapshot;
        JsonNode snapshot = ConversionTestSupport.ReadNode(disagreementSnapshotPath);
        snapshot["conversion_id"] = "33333333-3333-3333-3333-333333333333";
        ConversionTestSupport.WriteJson(disagreementSnapshotPath, snapshot);
        string disagreementRecoveryPath = ConversionWorkTree.Open(disagreement).Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(disagreementRecoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(disagreementSnapshotPath));
        ConversionTestSupport.WriteJson(disagreementRecoveryPath, recovery);

        BookWorkflow reopened = ReadyWorkflow.Open(
            dataRoot,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.False(reopened.ReadSnapshot().Unfinished is not null);
        Assert.True(File.Exists(ConversionWorkTree.Open(orphan).Snapshot));
        Assert.True(File.Exists(ConversionWorkTree.Open(disagreement).Snapshot));
        Assert.True(File.Exists(ConversionWorkTree.Open(disagreement).Recovery));

        ImportResult imported = reopened.Import(reference.EpubPath);
        Assert.NotNull(imported);
        Assert.True(File.Exists(ConversionWorkTree.Open(orphan).Snapshot));
        Assert.True(File.Exists(ConversionWorkTree.Open(disagreement).Snapshot));
    }

    [Fact]
    public async Task A_work_tree_without_a_pair_is_not_offered_and_does_not_block_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-precheckpoint");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        string workRoot = ready.Tree.Root;
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.False(reopened.ReadSnapshot().Unfinished is not null);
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
        string recoveryPath = ready.Tree.Recovery;
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = new string('0', 64);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongHash = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongHash.ReadSnapshot().Unfinished);
        Assert.False(wrongHash.ReadSnapshot().Unfinished is not null);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["conversion_id"] = "99999999-9999-9999-9999-999999999999";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongId = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongId.ReadSnapshot().Unfinished);
        Assert.False(wrongId.ReadSnapshot().Unfinished is not null);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.NotNull(restored.ReadSnapshot().Unfinished);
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
        string recoveryPath = ready.Tree.Recovery;
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        Assert.True(File.Exists(ready.Tree.Snapshot));

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["finalize_complete"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow contradicted = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(contradicted.ReadSnapshot().Unfinished);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["audio_metadata_path"] = $"books/elsewhere/{folder}.json";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongPath = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(wrongPath.ReadSnapshot().Unfinished);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["content_sha256"] = "";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow noHash = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(noHash.ReadSnapshot().Unfinished);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["cleanup_pending"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow cleanupDone = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Null(cleanupDone.ReadSnapshot().Unfinished);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        Assert.NotNull(restored.ReadSnapshot().Unfinished);
    }

    [Fact]
    public async Task A_pre_patch_url_only_chunk_is_dropped_on_recovery()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-url-only-chunk");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        const string urlOnly = "Discord: https://discord.gg/abc";

        // A chunk frozen before the speech-form filter existed: its label and URL read as
        // speakable source text, but its speech form is empty, so no provider may receive it.
        JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot);
        JsonNode chunk = snapshot["chunks"]!.AsArray()[5]!;
        chunk["text"] = urlOnly;
        chunk["text_sha256"] = ConversionTestSupport.Sha256Of(Encoding.UTF8.GetBytes(urlOnly));
        ConversionTestSupport.WriteJson(ready.Tree.Snapshot, snapshot);
        JsonNode recovery = ConversionTestSupport.ReadNode(ready.Tree.Recovery);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(ready.Tree.Snapshot));
        ConversionTestSupport.WriteJson(ready.Tree.Recovery, recovery);

        ConversionRecoveryRecord? record = ConversionRecovery.TryLoad(ready.Tree);

        Assert.NotNull(record);
        Assert.DoesNotContain(record.Snapshot.Chunks, candidate => candidate.Text == urlOnly);
        Assert.Equal(9, record.Snapshot.Chunks.Count);
    }

    [Fact]
    public async Task A_snapshot_under_the_previous_schema_is_refused_and_kept()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-old-schema");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string snapshotPath = ready.Tree.Snapshot;
        string recoveryPath = ready.Tree.Recovery;
        JsonNode snapshot = ConversionTestSupport.ReadNode(snapshotPath);
        snapshot["schema_version"] = ConversionSnapshot.CurrentSchemaVersion - 1;
        ConversionTestSupport.WriteJson(snapshotPath, snapshot);
        byte[] rewritten = File.ReadAllBytes(snapshotPath);
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(rewritten);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);

        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.True(File.Exists(snapshotPath));
        Assert.True(File.Exists(recoveryPath));
        Assert.Empty(provider.Requests);

        JsonNode restoredSnapshot = ConversionTestSupport.ReadNode(snapshotPath);
        restoredSnapshot["schema_version"] = ConversionSnapshot.CurrentSchemaVersion;
        ConversionTestSupport.WriteJson(snapshotPath, restoredSnapshot);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(snapshotPath));
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        Assert.NotNull(ReadyWorkflow.Open(dataRoot, provider).ReadSnapshot().Unfinished);
    }

    [Fact]
    public async Task A_torn_recovery_json_is_rebuilt_from_chunk_records_and_resumed_without_resynthesis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-torn-salvage");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string recoveryPath = ready.Tree.Recovery;
        string chunk0Path = Path.Combine(ready.Tree.Native, "chunk-000000.mp3");
        byte[] chunk0Bytes = File.ReadAllBytes(chunk0Path);
        DateTime chunk0Written = File.GetLastWriteTimeUtc(chunk0Path);

        // The frozen-PC condition: the OS died mid-rewrite, so the file kept its size but lost
        // every byte.
        File.WriteAllBytes(recoveryPath, new byte[new FileInfo(recoveryPath).Length]);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);

        UnfinishedConversion? offer = reopened.ReadSnapshot().Unfinished;
        Assert.NotNull(offer);
        Assert.Equal(ReadyWorkflow.ConversionId, offer.ConversionId);
        Assert.Equal(2, offer.CommittedChunks);
        Assert.Equal(10, offer.TotalChunks);
        Assert.Empty(provider.Requests);

        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, reopened.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(8, provider.Requests.Count);
        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        Assert.Equal(chunk0Bytes, File.ReadAllBytes(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(chunk0Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000000.mp3")));
        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        Assert.Equal(10, final["chunks"]!.AsArray().Count);
        Assert.Null(final["failure"]);
    }

}
