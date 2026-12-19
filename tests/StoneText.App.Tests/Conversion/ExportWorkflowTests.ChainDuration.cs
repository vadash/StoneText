using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The export part duration rule when the audio chain runs: per-chunk edge trimming may shorten
/// each member by its measured edge silence plus one tolerance, so genuine trimming passes while a
/// vanished member fails, a legacy member without a measurement keeps its full-chunk allowance,
/// and a chain without silence removal keeps the member-duration tolerance window.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    [Fact]
    public async Task A_chain_on_part_trimmed_to_measured_active_speech_is_accepted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-trim");
        ExportRunResult result = await RunSinglePartExportAsync(
            caseDirectory, measuredDuration: 3.88, activeDurationSeconds: 1.8);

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
    public async Task A_chain_on_part_that_loses_a_chunk_is_rejected_by_active_speech_bounds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-truncated");
        ExportRunResult result = await RunSinglePartExportAsync(
            caseDirectory, measuredDuration: 2.08, activeDurationSeconds: 1.8);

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
    public async Task A_chain_on_part_without_active_measurements_keeps_the_full_chunk_allowance()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-legacy");
        ExportRunResult result = await RunSinglePartExportAsync(
            caseDirectory, measuredDuration: 2.5, activeDurationSeconds: null);

        Assert.Null(result.Export.Failure);
        Assert.Equal(1, result.Export.CompletedParts);
        Assert.Single(result.Recovery.Parts);
    }

    [Fact]
    public async Task A_chain_without_silence_removal_rejects_the_same_trim()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-chain-no-silence");
        ExportRunResult result = await RunSinglePartExportAsync(
            caseDirectory, measuredDuration: 3.88, activeDurationSeconds: 1.8, silenceRemoval: false);

        Assert.NotNull(result.Export.Failure);
        Assert.Equal(ConversionStage.Export, result.Export.Failure!.Stage);
        Assert.Empty(result.Recovery.Parts);
    }

    private static async Task<ExportRunResult> RunSinglePartExportAsync(
        string caseDirectory,
        double measuredDuration,
        double? activeDurationSeconds,
        bool silenceRemoval = true)
    {
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        OutputPolicy policy = ChapterPartPlannerTests.DefaultPolicy() with
        {
            SilenceRemovalEnabled = silenceRemoval,
            SentenceGapMs = 280,
        };
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            [
                ChapterPartPlannerTests.Chunk(0, 0, 100) with { Seam = SeamClass.Sentence },
                ChapterPartPlannerTests.Chunk(1, 0, 100),
            ],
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
                chunk,
                $"native/{chunk.ChunkId}.mp3",
                $"sha-{chunk.Index}",
                2.0,
                ActiveDurationSeconds: activeDurationSeconds)),
        ];

        await export.RunAsync(new CommittedChunkFeed(committed, AsyncEnumerable.Empty<CommittedChunk>()));

        return new ExportRunResult(export, recovery);
    }

    private sealed record ExportRunResult(ConversionExportRun Export, ConversionRecoveryLedger Recovery);
}
