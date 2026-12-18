using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The export part duration rule when the audio chain runs: a chain with silence removal may trim
/// leading silence from the first member, so a small shortening passes and a truncated encode
/// fails, while a chain without silence removal keeps the member-duration tolerance window.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    [Fact]
    public async Task A_chain_on_part_shortened_by_leading_silence_trim_is_accepted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-trim");
        ExportRunResult result = await RunSinglePartExportAsync(caseDirectory, measuredDuration: 3.5);

        Assert.Null(result.Export.Failure);
        Assert.Equal(1, result.Export.CompletedParts);
        Assert.Single(result.Recovery.Parts);
        Assert.Equal(
            ["000100.opus"],
            Directory.GetFiles(result.Export.BookDirectory, "*.opus")
                .Select(path => Path.GetFileName(path)!)
                .ToArray());
        Assert.Empty(Directory.GetFiles(result.Export.BookDirectory, "*.tmp"));
    }

    [Fact]
    public async Task A_chain_on_part_truncated_below_the_leading_silence_allowance_is_rejected()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-truncated");
        ExportRunResult result = await RunSinglePartExportAsync(caseDirectory, measuredDuration: 1.0);

        ConversionFailedException? failure = result.Export.Failure;
        Assert.NotNull(failure);
        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Equal("000100.opus", failure.PartFileName);
        Assert.Contains("member chunk(s) total 4", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(result.Recovery.Parts);
        Assert.Empty(Directory.GetFiles(result.Export.BookDirectory, "*.opus"));
        Assert.Empty(Directory.GetFiles(result.Export.BookDirectory, "*.tmp"));
    }

    [Fact]
    public async Task A_chain_without_silence_removal_rejects_the_same_leading_silence_shortening()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-no-silence");
        ExportRunResult result = await RunSinglePartExportAsync(
            caseDirectory, measuredDuration: 3.5, silenceRemoval: false);

        Assert.NotNull(result.Export.Failure);
        Assert.Equal(ConversionStage.Export, result.Export.Failure!.Stage);
        Assert.Empty(result.Recovery.Parts);
    }

    private static async Task<ExportRunResult> RunSinglePartExportAsync(
        string caseDirectory, double measuredDuration, bool silenceRemoval = true)
    {
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        OutputPolicy policy = ChapterPartPlannerTests.DefaultPolicy() with
        {
            SilenceRemovalEnabled = silenceRemoval,
        };
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)],
            policy);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => ScriptedOpusEncoder.WritePart(request, measuredDuration),
        };
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var export = new ConversionExportRun(
            snapshot, plan, ConversionWorkTree.Open(workRoot), booksParent, encoder, concurrency: 1, recovery, cancellation,
            validationParallelism: 2);
        CommittedChunk[] committed =
        [
            .. snapshot.Chunks.Select(chunk => new CommittedChunk(
                chunk, $"native/{chunk.ChunkId}.mp3", $"sha-{chunk.Index}", 2.0)),
        ];

        await export.RunAsync(new CommittedChunkFeed(committed, AsyncEnumerable.Empty<CommittedChunk>()));

        return new ExportRunResult(export, recovery);
    }

    private sealed record ExportRunResult(ConversionExportRun Export, ConversionRecoveryLedger Recovery);
}
