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
/// The frozen conversion runner exceptions at its seam over a real work tree, a scripted provider,
/// and a scripted encoder. These cases own export-failure precedence, encoder-construction failure,
/// and zero-part finalization; workflow tests own successful runs, resume, cancellation, and cleanup.
/// </summary>
public sealed class FrozenConversionTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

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
            .Runner(updates.Add, cancellation, baseline: ResumeBaseline.Empty with { Synthesize = false })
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
        JsonSerializer.Deserialize<RecoveryDocument>(File.ReadAllBytes(path), ConversionJson.Options)!;

    /// <summary>Collects the runner's reports; a part report and a synthesis report can arrive at once.</summary>
    private sealed class UpdateRecorder
    {
        private readonly List<FrozenConversionUpdate> _updates = [];

        public void Add(FrozenConversionUpdate update)
        {
            lock (_updates)
                _updates.Add(update);
        }

        public FrozenConversionUpdate[] All()
        {
            lock (_updates)
                return [.. _updates];
        }
    }

    /// <summary>
    /// One frozen run over a real work tree: the checkpoint on disk, a scripted provider, and the
    /// identity, paths, and request the runner needs. A test supplies the sink, the baseline, and the
    /// cancellation its scenario adds.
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
            ResumeBaseline? baseline = null,
            Func<IOpusPartEncoder>? createEncoder = null) =>
            new(
                new FrozenAttempt(
                    Snapshot: Snapshot,
                    SnapshotSha256: SnapshotSha256,
                    Identity: Identity,
                    Chunks: Snapshot.Chunks,
                    Tree: Tree,
                    Baseline: baseline ?? ResumeBaseline.Empty),
                new FrozenRunContext(
                    Providers: Registry,
                    IdentitySource: _ => Identity,
                    CreateEncoder: createEncoder ?? (() => new ScriptedOpusEncoder()),
                    CreateSampleDecoder: null,
                    DataRoot: DataRoot,
                    BooksParent: Workspace.BooksParent,
                    WorkParent: Workspace.WorkParent,
                    ExportConcurrency: 2,
                    ValidationParallelism: 2,
                    RunCancellation: runCancellation,
                    Report: report,
                    RetryDelay: static (_, _) => Task.CompletedTask));
    }
}
