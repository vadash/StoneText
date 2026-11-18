using System.Text.Json;
using StoneText.App.Audio;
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
/// status. The edge rules live here too: a seeded resume reuses committed work, an export failure
/// outranks a synthesis failure, the encoder is created lazily, a cleanup failure is recorded and
/// typed, a cancellation keeps committed audio without finalizing, and a book with no parts still
/// finalizes and cleans up.
/// </summary>
public sealed class FrozenConversionTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_fresh_run_reports_both_chunks_and_the_part_then_completes_and_cleans_up()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-fresh");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]),
            NarratorProvider());
        byte[]? recoveryAtFinalized = null;
        var updates = new UpdateRecorder(update =>
        {
            if (update.Phase == ConversionPhase.Finalized)
                recoveryAtFinalized = File.ReadAllBytes(run.Tree.Recovery);
        });
        using var cancellation = new CancellationTokenSource();

        FrozenConversionOutcome outcome = await run
            .Runner(updates.Add, cancellation)
            .RunAsync()
            .WaitAsync(Wait);
        FrozenConversionUpdate[] reported = updates.All();

        // The first report settles the plan before any chunk commits.
        Assert.Equal(1, reported[0].TotalParts);
        Assert.Equal(0, reported[0].CompletedParts);
        Assert.False(reported[0].SynthesisSettled);

        // The fresh run commits both chunks in order and never counts a fallback.
        int[] chunkCounts = ChunkCounts(reported);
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
        Assert.False(Directory.Exists(run.Tree.Root));

        // The record it left at finalization names both chunks, the part, and its metadata commit.
        Assert.NotNull(recoveryAtFinalized);
        RecoveryDocument recovery = ReadRecovery(recoveryAtFinalized!);
        Assert.Equal(2, recovery.Chunks.Count);
        RecoveryPart recorded = Assert.Single(recovery.Parts!);
        Assert.Equal("000100.opus", recorded.FileName);
        Assert.Equal(["chunk-000000", "chunk-000001"], recorded.Inputs.Select(input => input.ChunkId).ToArray());
        Assert.Equal(ConversionRecoveryLedger.FinalizePhase, recovery.Phase);
        Assert.True(recovery.Finalization!.FinalizeComplete);

        // The finished book holds the one part and both metadata copies, and the metadata names it.
        Assert.Equal(
            ["000100.opus"],
            Directory.GetFiles(BookFolder(run), "*.opus").Select(path => Path.GetFileName(path)!).ToArray());
        (byte[] audioMetadata, byte[] parentMetadata) = MetadataCopies(run);
        Assert.Equal(audioMetadata, parentMetadata);
        ExportedBookMetadata metadata = JsonSerializer.Deserialize<ExportedBookMetadata>(
            audioMetadata, ConversionJson.Options)!;
        Assert.Equal("book", metadata.Source.BookStem);
        ExportedPart exported = Assert.Single(metadata.Parts);
        Assert.Equal("000100.opus", exported.FileName);
        Assert.Equal(["chunk-000000", "chunk-000001"], exported.ChunkIds);
    }

    [Fact]
    public async Task A_seeded_resume_reuses_the_recorded_part_and_finalizes_without_synthesizing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-seeded");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]),
            NarratorProvider());
        using var capture = new WorkTreeCapture(
            run.Tree.Root, Path.Combine(caseDirectory, "captured-finalized"));
        var firstUpdates = new UpdateRecorder(update =>
        {
            if (update.Phase == ConversionPhase.Finalized)
                capture.Capture();
        });
        using (var firstCancellation = new CancellationTokenSource())
        {
            await run.Runner(firstUpdates.Add, firstCancellation).RunAsync().WaitAsync(Wait);
        }
        Assert.True(capture.Captured, "The first run never reported finalized.");
        capture.Restore(run.Tree.Root);

        // The restore is the state the workflow hands a resume: the pair plus its validation.
        ConversionRecoveryRecord record = ConversionRecovery.TryLoad(run.Tree)
            ?? throw new InvalidOperationException("The finalized pair did not load back from its copy.");
        RecoveryValidation validation = ConversionRecovery.ValidateAndRepair(record, run.Identity);
        Assert.Equal(2, validation.Entries.Count);
        RecoveryPart recordedPart = Assert.Single(record.Recovery.Parts!);
        Assert.Equal("000100.opus", recordedPart.FileName);
        string bookFolder = BookFolder(run);
        Dictionary<string, (string Hash, DateTime Written)> partsBefore = ConversionTestSupport.PartState(bookFolder);
        (byte[] audioBefore, byte[] parentBefore) = MetadataCopies(run);
        int requestsBefore = run.Provider.Requests.Count;

        var resumeEncoder = new ScriptedOpusEncoder();
        var resumeUpdates = new UpdateRecorder();
        using var resumeCancellation = new CancellationTokenSource();
        FrozenConversionOutcome outcome = await run
            .Runner(
                resumeUpdates.Add,
                resumeCancellation,
                seeded: new SeededConversion(
                    validation.Committed, validation.Entries, record.Recovery.Parts ?? [], Synthesize: false),
                continuation: new RecoveryContinuation(record.Recovery.Phase, record.Recovery.Finalization),
                createEncoder: () => resumeEncoder)
            .RunAsync()
            .WaitAsync(Wait);

        FrozenConversionUpdate[] reported = resumeUpdates.All();
        // Nothing is synthesized: no chunk report and no provider or encoder request appears.
        Assert.DoesNotContain(reported, update => update.Phase == ConversionPhase.Synthesizing);
        Assert.Empty(ChunkCounts(reported));
        Assert.Equal(requestsBefore, run.Provider.Requests.Count);
        Assert.Empty(resumeEncoder.Requests);
        Assert.True(reported[0].SynthesisSettled);

        // The recorded part is counted and reused, never claimed as this run's own work.
        FrozenConversionUpdate part = Assert.Single(
            reported, update => update.Phase == ConversionPhase.Exporting && update.CompletedParts == 1);
        Assert.Null(part.CommittedPart);
        Assert.Equal(
            [ConversionPhase.Finalizing, ConversionPhase.Finalized, ConversionPhase.Cleaning],
            reported.TakeLast(3).Select(update => update.Phase));

        // Finalization and cleanup ran again, and the committed bytes were never rewritten.
        Assert.Equal(new FrozenConversionOutcome(2, 2, 1, 1), outcome);
        Assert.False(Directory.Exists(run.Tree.Root));
        ConversionTestSupport.AssertPartsUnchanged(partsBefore, bookFolder);
        (byte[] audioAfter, byte[] parentAfter) = MetadataCopies(run);
        Assert.Equal(audioBefore, audioAfter);
        Assert.Equal(parentBefore, parentAfter);
    }

    [Fact]
    public async Task An_export_failure_wins_over_a_synthesis_failure_and_keeps_the_committed_chunk()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-precedence");
        var encodeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var provider = NarratorProvider(
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                        request, settings, cancellation);
                }
                // The later chunk fails only once the export is inside its encode, so both
                // failures exist when the runner chooses which one to report.
                if (!encodeStarted.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None))
                    throw new InvalidOperationException("The export never started encoding.");
                throw new TtsFailedException("The provider stopped.", TtsFailureKind.WorkerReported);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (_, cancellation) =>
            {
                encodeStarted.TrySetResult();
                // The synthesis failure cancels the run before it records itself, so waiting for
                // that cancellation holds the encoder until the synthesis error is durable.
                if (!cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)))
                    throw new InvalidOperationException("The synthesis failure never arrived.");
                throw new InvalidOperationException("The encoder stopped.");
            },
        };
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0), ChapterPartPlannerTests.Chapter(1)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 1, 100)]),
            provider);
        var updates = new UpdateRecorder();
        using var cancellation = new CancellationTokenSource();

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => run.Runner(updates.Add, cancellation, createEncoder: () => encoder).RunAsync().WaitAsync(Wait));

        // The export failure is the one reported, and the committed chunk of the earlier chapter stays.
        Assert.True(
            failure.Stage == ConversionStage.Export,
            $"The run reported {failure.Stage}: {failure.Reason}");
        Assert.Equal("000100.opus", failure.PartFileName);
        Assert.Contains("The encoder stopped.", failure.Reason, StringComparison.Ordinal);
        Assert.True(encodeStarted.Task.IsCompleted, "The encoder never ran.");
        Assert.True(calls >= 2, "The provider was never asked for the second chunk.");
        RecoveryDocument record = ReadRecovery(run.Tree.Recovery);
        Assert.Equal(ConversionStage.Synthesis, record.Failure!.Stage);
        Assert.Single(record.Chunks);
        Assert.True(File.Exists(run.Tree.NativeAudio("chunk-000000", "mp3")));
        Assert.Single(Directory.GetFiles(run.Tree.Native, "*.mp3"));

        // Neither finalization nor cleanup ran, and the failed export left no book metadata.
        Assert.True(Directory.Exists(run.Tree.Root));
        AssertNoMetadata(run);
        Assert.DoesNotContain(
            updates.All(),
            update => update.Phase is ConversionPhase.Finalizing
                or ConversionPhase.Finalized
                or ConversionPhase.Cleaning);
    }

    [Fact]
    public async Task An_encoder_the_composition_cannot_create_fails_the_export_before_any_work()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-encoder");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]),
            NarratorProvider());
        var updates = new UpdateRecorder();
        using var cancellation = new CancellationTokenSource();

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => run
                .Runner(
                    updates.Add,
                    cancellation,
                    createEncoder: () => throw new InvalidOperationException("The encoder pair is missing."))
                .RunAsync()
                .WaitAsync(Wait));

        // The failure is the typed export failure, reported before anything ran.
        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Contains("The encoder pair is missing.", failure.Reason, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(updates.All()).TotalParts);
        Assert.Empty(run.Provider.Requests);
        Assert.True(Directory.Exists(run.Tree.Root));
        Assert.False(Directory.Exists(BookFolder(run)));
    }

    [Fact]
    public async Task A_cleanup_that_cannot_delete_throws_at_the_cleanup_stage_and_leaves_the_workflow_cleanup_pending()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-cleanup");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]),
            NarratorProvider());
        string lockedPath = run.Tree.NativeRecord("chunk-000000");
        FileStream? locked = null;
        // The record is written before its commit report, so holding it there fails only the
        // delete: synthesis, export, and finalization never read this file.
        var updates = new UpdateRecorder(update =>
        {
            if (locked is null && update.CompletedChunks is not null && File.Exists(lockedPath))
                locked = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);
        });
        var reopened = default(BookWorkflow);
        try
        {
            using var cancellation = new CancellationTokenSource();
            ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
                () => run.Runner(updates.Add, cancellation).RunAsync().WaitAsync(Wait));

            // The cleanup stage owns the failure, and the retained record names the same problem.
            Assert.Equal(ConversionStage.Cleanup, failure.Stage);
            Assert.Contains("could not be deleted", failure.Reason, StringComparison.Ordinal);
            Assert.True(Directory.Exists(run.Tree.Root));
            Assert.Single(Directory.GetFiles(BookFolder(run), "*.opus"));
            Assert.Equal(
                [ConversionPhase.Finalizing, ConversionPhase.Finalized, ConversionPhase.Cleaning],
                updates.All().TakeLast(3).Select(update => update.Phase));
            ConversionRecoveryRecord record = ConversionRecovery.TryLoad(run.Tree)
                ?? throw new InvalidOperationException("The retained recovery record did not load.");
            Assert.Equal(ConversionStage.Cleanup, record.Recovery.Failure!.Stage);
            Assert.Contains("could not be deleted", record.Recovery.Failure.Reason, StringComparison.Ordinal);

            // The workflow settles that failure as cleanup-pending while the delete still fails,
            // and keeps the conversion offered with the recorded problem.
            reopened = ReadyWorkflow.Open(run.DataRoot, NarratorProvider());
            UnfinishedConversion offer = Assert.IsType<UnfinishedConversion>(reopened.ReadSnapshot().Unfinished);
            Assert.Equal(ConversionFinalizeState.Finalized, offer.FinalizeState);
            Assert.Contains("could not be deleted", offer.CleanupProblem!, StringComparison.Ordinal);
            ConversionFailedException retry = await Assert.ThrowsAsync<ConversionFailedException>(
                () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));
            Assert.Equal(ConversionStage.Cleanup, retry.Stage);
            ConversionStatus pending = reopened.ReadSnapshot().Conversion;
            Assert.Equal(ConversionPhase.CleanupPending, pending.Phase);
            Assert.Equal(ConversionStage.Cleanup, pending.Stage);
            Assert.Equal(retry.Reason, pending.Failure!.Reason);
        }
        finally
        {
            locked?.Dispose();
        }

        // Releasing the lock lets the cleanup-only resume finish the delete and complete the book.
        BookWorkflow cleaner = reopened
            ?? throw new InvalidOperationException("The reopening workflow was never built.");
        await cleaner.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);
        Assert.Equal(ConversionPhase.Completed, cleaner.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(run.Tree.Root));
    }

    [Fact]
    public async Task A_cancelled_run_keeps_its_committed_chunk_and_never_finalizes()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-cancelled");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator(
                [ChapterPartPlannerTests.Chapter(0)],
                [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)]),
            NarratorProvider(
                (request, settings, cancellation) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                        request, settings, CancellationToken.None);
                },
                ScriptedProviderDescriptions.EdgeWithConcurrency(1)));
        using var cancellation = new CancellationTokenSource();
        var updates = new UpdateRecorder(update =>
        {
            if (update.CompletedChunks == 1)
                cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => run.Runner(updates.Add, cancellation).RunAsync().WaitAsync(Wait));

        // The one committed chunk and its record stay; nothing finalizes or deletes them.
        Assert.Equal([1], ChunkCounts(updates.All()));
        Assert.Single(Directory.GetFiles(run.Tree.Native, "*.mp3"));
        Assert.Single(ReadRecovery(run.Tree.Recovery).Chunks);
        Assert.True(Directory.Exists(run.Tree.Root));
        AssertNoMetadata(run);
        Assert.DoesNotContain(
            updates.All(),
            update => update.Phase is ConversionPhase.Finalizing
                or ConversionPhase.Finalized
                or ConversionPhase.Cleaning);
    }

    [Fact]
    public async Task A_snapshot_that_plans_no_parts_still_finalizes_and_cleans_up()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("frozen-runner-zero-parts");
        var run = RunnerCase.Create(
            caseDirectory,
            SnapshotWithNarrator([ChapterPartPlannerTests.Chapter(0)], []),
            NarratorProvider(
                (_, _, _) => throw new InvalidOperationException("A zero-part run must not synthesize.")));
        var updates = new UpdateRecorder();
        using var cancellation = new CancellationTokenSource();

        FrozenConversionOutcome outcome = await run
            .Runner(updates.Add, cancellation, seeded: new SeededConversion([], [], [], Synthesize: false))
            .RunAsync()
            .WaitAsync(Wait);

        // The plan names no part, yet the book is exported and its work tree removed.
        Assert.Equal(new FrozenConversionOutcome(0, 0, 0, 0), outcome);
        Assert.Equal(0, updates.All()[0].TotalParts);
        Assert.DoesNotContain(updates.All(), update => update.Phase == ConversionPhase.Synthesizing);
        Assert.False(Directory.Exists(run.Tree.Root));
        Assert.Empty(run.Provider.Requests);

        // Both metadata copies hold a book with no parts, and they are the only output.
        Assert.Equal(
            [Path.GetFileName(BookFolder(run)) + ".json"],
            Directory.GetFileSystemEntries(BookFolder(run))
                .Select(path => Path.GetFileName(path)!)
                .ToArray());
        (byte[] audioMetadata, byte[] parentMetadata) = MetadataCopies(run);
        Assert.Equal(audioMetadata, parentMetadata);
        ExportedBookMetadata metadata = JsonSerializer.Deserialize<ExportedBookMetadata>(
            audioMetadata, ConversionJson.Options)!;
        Assert.Empty(metadata.Parts);
        Assert.Equal("book", metadata.Source.BookStem);
    }

    /// <summary>
    /// The frozen snapshot the runner cases use: the planner fixture's book with a narrator
    /// assignment, because a real synthesis run commits each chunk through its role's voice.
    /// </summary>
    private static ConversionSnapshot SnapshotWithNarrator(
        IReadOnlyList<SnapshotChapter> chapters, IReadOnlyList<SynthesisChunk> chunks) =>
        ChapterPartPlannerTests.Snapshot(chapters, chunks) with
        {
            Assignments = [new SnapshotAssignment("narrator", null, EdgeProvider.ProviderId, "voice-narrator", "auto")],
        };

    private static ScriptedProvider NarratorProvider(
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult>? synthesize = null,
        TtsProviderDescription? description = null) =>
        new(
            ConversionTestSupport.CatalogFor("voice-narrator"),
            synthesize ?? ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            description);

    private static int[] ChunkCounts(IReadOnlyList<FrozenConversionUpdate> reported) =>
        [.. reported
            .Where(update => update.Phase == ConversionPhase.Synthesizing && update.CompletedChunks is not null)
            .Select(update => update.CompletedChunks!.Value)];

    private static string BookFolder(RunnerCase run) =>
        Path.Combine(
            run.Workspace.BooksParent,
            BookOutput.FolderName(run.Snapshot.Book.BookStem, run.Snapshot.ConversionId));

    /// <summary>The two exported metadata copies of the case's finished book, read as raw bytes.</summary>
    private static (byte[] Audio, byte[] Parent) MetadataCopies(RunnerCase run)
    {
        string folderName = BookOutput.FolderName(run.Snapshot.Book.BookStem, run.Snapshot.ConversionId);
        string booksParent = run.Workspace.BooksParent;
        return (
            File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folderName)),
            File.ReadAllBytes(BookOutput.ParentMetadataPath(booksParent, folderName)));
    }

    /// <summary>Asserts neither metadata copy of the case's book was written.</summary>
    private static void AssertNoMetadata(RunnerCase run)
    {
        string folderName = BookOutput.FolderName(run.Snapshot.Book.BookStem, run.Snapshot.ConversionId);
        string booksParent = run.Workspace.BooksParent;
        Assert.False(File.Exists(BookOutput.AudioMetadataPath(booksParent, folderName)));
        Assert.False(File.Exists(BookOutput.ParentMetadataPath(booksParent, folderName)));
    }

    private static RecoveryDocument ReadRecovery(string path) =>
        ReadRecovery(File.ReadAllBytes(path));

    private static RecoveryDocument ReadRecovery(byte[] bytes) =>
        JsonSerializer.Deserialize<RecoveryDocument>(bytes, ConversionJson.Options)!;

    /// <summary>Collects the runner's reports; a part report and a synthesis report can arrive at once.</summary>
    private sealed class UpdateRecorder(Action<FrozenConversionUpdate>? observe = null)
    {
        private readonly List<FrozenConversionUpdate> _updates = [];

        public void Add(FrozenConversionUpdate update)
        {
            lock (_updates)
                _updates.Add(update);
            observe?.Invoke(update);
        }

        public FrozenConversionUpdate[] All()
        {
            lock (_updates)
                return [.. _updates];
        }
    }

    /// <summary>
    /// One frozen run over a real work tree: the checkpoint on disk, a scripted provider, and the
    /// identity, paths, and request the runner needs. A test supplies the sink, the seed, the
    /// continuation, and the cancellation its scenario adds.
    /// </summary>
    private sealed class RunnerCase
    {
        private RunnerCase(
            string dataRoot,
            ConversionWorkspace workspace,
            ConversionSnapshot snapshot,
            ConversionWorkTree tree,
            string snapshotSha256,
            ScriptedProvider provider,
            TtsProviderRegistry registry,
            SynthesisIdentity identity)
        {
            DataRoot = dataRoot;
            Workspace = workspace;
            Snapshot = snapshot;
            Tree = tree;
            SnapshotSha256 = snapshotSha256;
            Provider = provider;
            Registry = registry;
            Identity = identity;
        }

        public string DataRoot { get; }

        public ConversionWorkspace Workspace { get; }

        public ConversionSnapshot Snapshot { get; }

        public ConversionWorkTree Tree { get; }

        public string SnapshotSha256 { get; }

        public ScriptedProvider Provider { get; }

        public TtsProviderRegistry Registry { get; }

        public SynthesisIdentity Identity { get; }

        public static RunnerCase Create(
            string caseDirectory, ConversionSnapshot snapshot, ScriptedProvider provider)
        {
            string dataRoot = Path.Combine(caseDirectory, "data");
            Directory.CreateDirectory(dataRoot);
            var workspace = new ConversionWorkspace(dataRoot);
            ConversionWorkTree tree = workspace.CreateConversionTree(snapshot.ConversionId);
            File.WriteAllBytes(tree.Snapshot, snapshot.Serialize());
            var registry = new TtsProviderRegistry([provider]);
            SynthesisIdentity identity = SynthesisIdentity.Capture(
                new Dictionary<string, string>(), registry, [EdgeProvider.ProviderId]);
            return new RunnerCase(
                dataRoot, workspace, snapshot, tree,
                AtomicFile.Sha256HexOfFile(tree.Snapshot), provider, registry, identity);
        }

        public FrozenConversionRunner Runner(
            FrozenConversionSink report,
            CancellationTokenSource runCancellation,
            SeededConversion? seeded = null,
            RecoveryContinuation? continuation = null,
            Func<IOpusPartEncoder>? createEncoder = null) =>
            new(
                new FrozenAttempt(
                    Snapshot: Snapshot,
                    SnapshotSha256: SnapshotSha256,
                    Identity: Identity,
                    Chunks: Snapshot.Chunks,
                    Tree: Tree,
                    Seeded: seeded ?? new SeededConversion([], [], [], Synthesize: true),
                    Continuation: continuation ?? new RecoveryContinuation(Phase: null, Finalization: null)),
                new FrozenRunContext(
                    Providers: Registry,
                    IdentitySource: _ => Identity,
                    CreateEncoder: createEncoder ?? (() => new ScriptedOpusEncoder()),
                    CreateSampleDecoder: null,
                    DataRoot: DataRoot,
                    BooksParent: Workspace.BooksParent,
                    WorkParent: Workspace.WorkParent,
                    ExportConcurrency: 2,
                    RunCancellation: runCancellation,
                    Report: report));
    }
}
