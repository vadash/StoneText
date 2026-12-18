using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The export run's one entry point: the chunks synthesis still delivers through the pending
/// stream are what make a chapter ready, and the run settles itself once that stream ends.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    [Fact]
    public async Task The_pending_stream_makes_a_chapter_ready_and_settles_the_run_when_it_ends()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-entry-pending");
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        var snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        Assert.Equal(1, plan.TotalParts);
        CommittedChunk[] committed = CommittedChunks(snapshot, durationSeconds: 1.0);
        Assert.Equal(2, committed.Length);

        int encodes = 0;
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                Interlocked.Increment(ref encodes);
                return ScriptedOpusEncoder.WritePart(request, 2.0);
            },
        };
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var export = new ConversionExportRun(
            snapshot, plan, ConversionWorkTree.Open(workRoot), booksParent, encoder, concurrency: 1, recovery, cancellation,
            validationParallelism: 2);
        var secondPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task run = export.RunAsync(new CommittedChunkFeed(
            [], Gated(committed, secondPending, releaseSecond.Task)));

        await secondPending.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, Volatile.Read(ref encodes));

        releaseSecond.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, Volatile.Read(ref encodes));
        Assert.Equal(1, export.CompletedParts);
        Assert.Null(export.Failure);
        Assert.Single(recovery.Parts);
        Assert.Single(Directory.GetFiles(export.BookDirectory, "*.opus"));
    }

    private static async IAsyncEnumerable<CommittedChunk> Gated(
        CommittedChunk[] chunks, TaskCompletionSource secondPending, Task releaseSecond)
    {
        yield return chunks[0];
        secondPending.SetResult();
        await releaseSecond;
        yield return chunks[1];
    }
}
