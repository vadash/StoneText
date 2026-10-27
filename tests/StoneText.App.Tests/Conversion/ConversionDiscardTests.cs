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
/// Discarding an unfinished conversion: exactly one work tree is deleted, protected paths survive,
/// a run in flight refuses the discard, and the newest offering comes next.
/// </summary>
public sealed class ConversionDiscardTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Discard_deletes_only_this_conversions_work_tree_and_protected_paths_survive()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string workParent = Path.Combine(dataRoot, "work");
        string customVoice = Path.Combine(dataRoot, "voices", "custom", "pack.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(customVoice)!);
        File.WriteAllText(customVoice, "voice");
        string otherWork = Path.Combine(workParent, "44444444-4444-4444-4444-444444444444");
        Directory.CreateDirectory(otherWork);
        File.WriteAllText(Path.Combine(otherWork, "notes.txt"), "other book");
        string unrelated = Path.Combine(workParent, "unrelated.txt");
        File.WriteAllText(unrelated, "keep");
        string output = Path.Combine(dataRoot, "output", "ready--x", "audio.opus");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, "audio");
        string metadata = Path.Combine(dataRoot, "output", "ready--x.json");
        File.WriteAllText(metadata, "{}");

        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, RecoveryTestSupport.IdleProvider());
        reopened.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(ready.WorkRoot));
        Assert.True(File.Exists(ready.EpubPath));
        Assert.True(File.Exists(customVoice));
        Assert.True(File.Exists(Path.Combine(otherWork, "notes.txt")));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(output));
        Assert.True(File.Exists(metadata));
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.UnfinishedConversion);

        ImportResult imported = reopened.Import(ready.EpubPath);
        Assert.NotNull(imported);
        Assert.Equal(ConversionPhase.Idle, reopened.ConversionStatus.Phase);
    }

    [Fact]
    public async Task Discard_is_refused_while_a_resumed_run_is_in_flight()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-inflight");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 1);

        Task resume = reopened.ResumeConversionAsync(CancellationToken.None);
        await entered.Task.WaitAsync(Wait);
        Assert.Throws<InvalidOperationException>(() => reopened.DiscardUnfinishedConversion());
        reopened.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume.WaitAsync(Wait));

        Assert.NotNull(reopened.UnfinishedConversion);
        Assert.True(Directory.Exists(ready.WorkRoot));
    }

    [Fact]
    public async Task Multiple_unfinished_conversions_offer_the_newest_then_the_next_after_discard()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-multiple");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string workParent = Path.Combine(ready.DataRoot, "work");
        string secondId = "55555555-5555-5555-5555-555555555555";
        string secondRoot = Path.Combine(workParent, secondId);
        WorkTreeCapture.CopyDirectory(ready.WorkRoot, secondRoot);
        string secondSnapshot = Path.Combine(secondRoot, "snapshot.json");
        JsonNode snapshot = ConversionTestSupport.ReadNode(secondSnapshot);
        snapshot["conversion_id"] = secondId;
        ConversionTestSupport.WriteJson(secondSnapshot, snapshot);
        string secondRecovery = Path.Combine(secondRoot, "recovery.json");
        JsonNode recovery = ConversionTestSupport.ReadNode(secondRecovery);
        recovery["conversion_id"] = secondId;
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(secondSnapshot));
        ConversionTestSupport.WriteJson(secondRecovery, recovery);

        DateTime older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(ready.WorkRoot, "recovery.json"), older);
        File.SetLastWriteTimeUtc(secondRecovery, older.AddMinutes(5));

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Equal(secondId, reopened.UnfinishedConversion!.ConversionId);

        reopened.DiscardUnfinishedConversion();
        Assert.Equal(ReadyWorkflow.ConversionId, reopened.UnfinishedConversion!.ConversionId);
        Assert.True(reopened.HasUnfinishedConversion);
        Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.UnfinishedConversion);
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }

    [Fact]
    public async Task A_locked_file_makes_discard_fail_visibly_and_the_retry_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-locked");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        string lockedPath = Path.Combine(ready.WorkRoot, "native", "chunk-000000.mp3");

        using (FileStream locked = new(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionCleanupException failure = Assert.Throws<ConversionCleanupException>(
                () => reopened.DiscardUnfinishedConversion());
            Assert.Contains("remains", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocks", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(reopened.HasUnfinishedConversion);
            Assert.NotNull(reopened.UnfinishedConversion);
            Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));
        }

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.False(Directory.Exists(ready.WorkRoot));
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }
}
