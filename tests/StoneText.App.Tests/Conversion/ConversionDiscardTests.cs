using System.Text.Json.Nodes;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Discarding an unfinished conversion: a run in flight refuses the discard, the newest offering comes
/// next, a failed discard keeps the failed stage line and records its own line, and a locked file fails
/// visibly with a retry that succeeds.
/// </summary>
public sealed class ConversionDiscardTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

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

        Assert.NotNull(reopened.ReadSnapshot().Unfinished);
        Assert.True(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Multiple_unfinished_conversions_offer_the_newest_then_the_next_after_discard()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-multiple");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string workParent = Path.Combine(ready.DataRoot, "work");
        string secondId = "55555555-5555-5555-5555-555555555555";
        string secondRoot = Path.Combine(workParent, secondId);
        WorkTreeCapture.CopyDirectory(ready.Tree.Root, secondRoot);
        string secondSnapshot = ConversionWorkTree.Open(secondRoot).Snapshot;
        JsonNode snapshot = ConversionTestSupport.ReadNode(secondSnapshot);
        snapshot["conversion_id"] = secondId;
        ConversionTestSupport.WriteJson(secondSnapshot, snapshot);
        string secondRecovery = ConversionWorkTree.Open(secondRoot).Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(secondRecovery);
        recovery["conversion_id"] = secondId;
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(secondSnapshot));
        ConversionTestSupport.WriteJson(secondRecovery, recovery);

        DateTime older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(ready.Tree.Recovery, older);
        File.SetLastWriteTimeUtc(secondRecovery, older.AddMinutes(5));

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        Assert.Equal(secondId, reopened.ReadSnapshot().Unfinished!.ConversionId);

        reopened.DiscardUnfinishedConversion();
        Assert.Equal(ReadyWorkflow.ConversionId, reopened.ReadSnapshot().Unfinished!.ConversionId);
        Assert.True(reopened.ReadSnapshot().Unfinished is not null);
        Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.ReadSnapshot().Unfinished is not null);
        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }

    [Fact]
    public async Task A_failed_discard_keeps_the_failed_stage_line_and_records_its_own_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-failed-stage");
        int calls = 0;
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 3)
                    throw new TtsFailedException(
                        "The service rejected the request.", TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 1);
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        ConversionStatus failed = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, failed.Phase);
        Assert.NotNull(failed.Failure);
        string stageLine = failed.StageText;
        string lockedPath = ready.Tree.NativeAudio("chunk-000000", "mp3");

        using (FileStream locked = new(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionCleanupException failure = Assert.Throws<ConversionCleanupException>(
                () => ready.Workflow.DiscardUnfinishedConversion());

            ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
            Assert.Equal(stageLine, status.StageText);
            Assert.Equal(failed.Failure, status.Failure);
            Assert.Equal(failure.Message, status.FailureText);
        }
    }

    [Fact]
    public async Task A_locked_file_makes_discard_fail_visibly_and_the_retry_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-locked");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        string lockedPath = ready.Tree.NativeAudio("chunk-000000", "mp3");

        using (FileStream locked = new(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionCleanupException failure = Assert.Throws<ConversionCleanupException>(
                () => reopened.DiscardUnfinishedConversion());
            Assert.Contains("remains", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocks", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(reopened.ReadSnapshot().Unfinished is not null);
            Assert.NotNull(reopened.ReadSnapshot().Unfinished);
            Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));
        }

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.ReadSnapshot().Unfinished is not null);
        Assert.False(Directory.Exists(ready.Tree.Root));
        Assert.Equal("", reopened.ReadSnapshot().Conversion.FailureText);
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }

    /// <summary>
    /// The preview cache is derived data outside every conversion: discarding an unfinished
    /// conversion removes its owned work tree and leaves the previews folder exactly as it was.
    /// </summary>
    [Fact]
    public async Task A_discard_leaves_the_preview_cache_alone()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-cache-discard");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string entry = PreviewEntry(ready.DataRoot, "edge");

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        reopened.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(ready.Tree.Root));
        Assert.True(File.Exists(entry));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(entry));
    }

    /// <summary>
    /// A completed conversion's cleanup removes its work tree and leaves nothing but the finished
    /// book; the derived preview cache is not its data and stays untouched.
    /// </summary>
    [Fact]
    public async Task A_completed_conversions_cleanup_leaves_the_preview_cache_alone()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-cache-cleanup");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        string workRoot = ready.Tree.Root;
        string entry = PreviewEntry(ready.DataRoot, "edge");

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(workRoot));
        Assert.True(File.Exists(entry));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(entry));
    }

    /// <summary>Places one preview entry under the DATA root's derived previews folder.</summary>
    private static string PreviewEntry(string dataRoot, string providerId)
    {
        string folder = Path.Combine(dataRoot, "previews", providerId);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "warmed-entry.mp3");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        return path;
    }
}
