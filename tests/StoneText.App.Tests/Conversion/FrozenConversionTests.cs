using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The frozen conversion runner seam over a real work tree, a scripted provider, and a scripted
/// encoder: the run plans, synthesizes, exports, finalizes, and cleans up without a book workflow,
/// and every report it sends carries the counters and facts the workflow writes into the live
/// status.
/// </summary>
public sealed class FrozenConversionTests
{
    [Fact]
    public async Task A_fresh_run_reports_both_chunks_and_the_part_then_completes_and_cleans_up()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-fresh");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workspace = new ConversionWorkspace(dataRoot);
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]) with
        {
            Assignments = [new SnapshotAssignment("narrator", null, EdgeProvider.ProviderId, "voice-narrator", "auto")],
        };
        ConversionWorkTree tree = workspace.CreateConversionTree(snapshot.ConversionId);
        File.WriteAllBytes(tree.Snapshot, snapshot.Serialize());
        string snapshotSha256 = AtomicFile.Sha256HexOfFile(tree.Snapshot);

        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor("voice-narrator"),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        var registry = new TtsProviderRegistry([provider]);
        SynthesisIdentity identity = SynthesisIdentity.Capture(
            new Dictionary<string, string>(), registry, [EdgeProvider.ProviderId]);
        var encoder = new ScriptedOpusEncoder();
        var updates = new List<FrozenConversionUpdate>();
        byte[]? recoveryAtFinalized = null;
        // The real sink is the workflow's gated state write; the fixture serializes the list the
        // same way, because a part report and a synthesis report can land at the same time.
        void Report(FrozenConversionUpdate update)
        {
            lock (updates)
                updates.Add(update);
            if (update.Phase == ConversionPhase.Finalized)
                recoveryAtFinalized = File.ReadAllBytes(tree.Recovery);
        }

        using var cancellation = new CancellationTokenSource();
        var runner = new FrozenConversionRunner(new FrozenConversionRequest(
            Snapshot: snapshot,
            Tree: tree,
            SnapshotSha256: snapshotSha256,
            FrozenIdentity: identity,
            Chunks: snapshot.Chunks,
            Seeded: new SeededConversion([], [], [], Synthesize: true),
            Widths: identity.GroupWidths,
            RunCancellation: cancellation,
            Report: Report,
            Providers: registry,
            IdentitySource: _ => identity,
            CreateEncoder: () => encoder,
            CreateSampleDecoder: null,
            DataRoot: dataRoot,
            BooksParent: workspace.BooksParent,
            WorkParent: workspace.WorkParent,
            ExportConcurrency: 2,
            Continuation: new RecoveryContinuation(Phase: null, Finalization: null)));

        FrozenConversionOutcome outcome = await runner.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));

        FrozenConversionUpdate[] reported;
        lock (updates)
            reported = [.. updates];

        // The first report settles the plan before any chunk commits.
        Assert.Equal(1, reported[0].TotalParts);
        Assert.Equal(0, reported[0].CompletedParts);
        Assert.False(reported[0].SynthesisSettled);

        // The fresh run commits both chunks in order and never counts a fallback.
        int[] chunkCounts = [.. reported
            .Where(update => update.Phase == ConversionPhase.Synthesizing && update.CompletedChunks is not null)
            .Select(update => update.CompletedChunks!.Value)];
        Assert.Equal([1, 2], chunkCounts);
        Assert.Equal(2, reported
            .Last(update => update.Phase == ConversionPhase.Synthesizing && update.CompletedChunks is not null)
            .TotalChunks);
        Assert.All(
            reported.Where(update => update.FallbackChunks is not null),
            update =>
            {
                Assert.Equal(0, update.FallbackChunks);
                Assert.Empty(update.FallbackRoles!);
            });

        // The one part is claimed with its count, and synthesis settles before finalization.
        FrozenConversionUpdate part = Assert.Single(reported, update => update.CommittedPart is not null);
        Assert.Equal(1, part.CompletedParts);
        Assert.Equal(1, part.TotalParts);
        Assert.Equal("000100.opus", part.CommittedPart!.FileName);
        Assert.Contains(reported, update => update.SynthesisSettled == true);
        Assert.Equal(
            [ConversionPhase.Finalizing, ConversionPhase.Finalized, ConversionPhase.Cleaning],
            reported.TakeLast(3).Select(update => update.Phase));
        FrozenConversionUpdate finalizing = Assert.Single(
            reported, update => update.Phase == ConversionPhase.Finalizing);
        Assert.Equal(2, finalizing.CompletedChunks);
        Assert.Equal(1, finalizing.CompletedParts);

        // The run ended complete: two chunks, one part, and no work tree left behind.
        Assert.Equal(new FrozenConversionOutcome(2, 2, 1, 1), outcome);
        Assert.False(Directory.Exists(tree.Root));

        // The record it left at finalization names both chunks, the part, and its metadata commit.
        Assert.NotNull(recoveryAtFinalized);
        RecoveryDocument recovery = JsonSerializer.Deserialize<RecoveryDocument>(
            recoveryAtFinalized!, ConversionJson.Options)!;
        Assert.Equal(2, recovery.Chunks.Count);
        RecoveryPart recorded = Assert.Single(recovery.Parts!);
        Assert.Equal("000100.opus", recorded.FileName);
        Assert.Equal(["chunk-000000", "chunk-000001"], recorded.Inputs.Select(input => input.ChunkId).ToArray());
        Assert.Equal(ConversionRecoveryLedger.FinalizePhase, recovery.Phase);
        Assert.True(recovery.Finalization!.FinalizeComplete);

        // The finished book holds the one part and both metadata copies, and the metadata names it.
        string folderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        string bookFolder = Path.Combine(workspace.BooksParent, folderName);
        Assert.Equal(
            ["000100.opus"],
            Directory.GetFiles(bookFolder, "*.opus").Select(path => Path.GetFileName(path)!).ToArray());
        string audioMetadataPath = BookOutput.AudioMetadataPath(workspace.BooksParent, folderName);
        string parentMetadataPath = BookOutput.ParentMetadataPath(workspace.BooksParent, folderName);
        Assert.Equal(File.ReadAllBytes(audioMetadataPath), File.ReadAllBytes(parentMetadataPath));
        ExportedBookMetadata metadata = JsonSerializer.Deserialize<ExportedBookMetadata>(
            File.ReadAllBytes(audioMetadataPath), ConversionJson.Options)!;
        Assert.Equal("book", metadata.Source.BookStem);
        ExportedPart exported = Assert.Single(metadata.Parts);
        Assert.Equal("000100.opus", exported.FileName);
        Assert.Equal(["chunk-000000", "chunk-000001"], exported.ChunkIds);
    }
}
