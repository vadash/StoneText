using System.Text.Json.Nodes;
using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The cleanup phase of the conversion lifecycle over real directories, driven through the
/// workflow seam: a successful run removes its owned work tree and leaves only the audio and both
/// metadata copies (A21), a finalized conversion whose snapshot a crash removed first is still
/// offered and cleans up without re-export or resynthesis (A21), a cleanup that cannot delete
/// leaves the conversion cleanup-pending, still offered and still blocking a new book (A21/A28),
/// a completed book can never resume, re-export, or restart (A21), and a discard removes only the
/// pending conversion's own tree while every protected path survives (A28).
/// </summary>
public sealed class CleanupWorkflowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A21_cleanup_success_leaves_only_the_audio_and_both_metadata_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-success");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Null(status.Failure);
        Assert.Equal(8, status.CompletedChunks);
        Assert.Equal(8, status.TotalChunks);
        Assert.Equal(2, status.CompletedParts);
        Assert.Equal(2, status.TotalParts);

        // The owned tree is gone and nothing else appeared under the work parent.
        Assert.False(Directory.Exists(workRoot));
        Assert.Empty(Directory.GetDirectories(Path.Combine(ready.DataRoot, "work")));

        // The book folder holds exactly the parts plus the metadata copy beside them, and the
        // parent copy above it exists. Byte identity of the two copies is proven once, by
        // FinalizationRecoveryTests.A_blocked_metadata_copy_keeps_the_other_copy_and_resume_writes_only_the_missing_one.
        string folder = ConversionTestSupport.BookFolder(ready);
        string folderName = Path.GetFileName(folder);
        Assert.Equal(
            ["000100.opus", "000200.opus", folderName + ".json"],
            Directory.GetFileSystemEntries(folder)
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray());
        string booksParent = Path.Combine(ready.DataRoot, "books");
        Assert.True(File.Exists(BookOutput.ParentMetadataPath(booksParent, folderName)));
        byte[] audioMetadata = File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folderName));

        // The surviving parts are the ones the metadata records, still present and non-empty.
        using JsonDocument metadata = JsonDocument.Parse(audioMetadata);
        JsonElement[] parts = metadata.RootElement.GetProperty("parts").EnumerateArray().ToArray();
        Assert.Equal(2, parts.Length);
        foreach (JsonElement part in parts)
        {
            string path = Path.Combine(folder, part.GetProperty("file_name").GetString()!);
            Assert.True(new FileInfo(path).Length > 0, path);
            Assert.True(part.GetProperty("duration_seconds").GetDouble() > 0);
        }
    }

    [Fact]
    public async Task A21_a_finalized_conversion_that_lost_its_snapshot_cleans_up_without_re_export_or_resynthesis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-marker-only");
        ReadyWorkflow first = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = first.Tree.Root;
        string folder = ConversionTestSupport.BookFolder(first);

        // Keep the finalized tree, then simulate a crash that removed the snapshot and the
        // disposable areas first and left one native file behind.
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(first, markerOnly: true);
        (byte[] audioBefore, byte[] parentBefore) = ConversionTestSupport.MetadataCopies(first);
        Dictionary<string, (string Hash, DateTime Written)> partsBefore =
            ConversionTestSupport.PartState(folder);
        string leftover = ConversionWorkTree.Open(workRoot).NativeAudio("chunk-000000", "mp3");
        Assert.True(File.Exists(leftover));

        bool analyzed = false;
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, _, _) => throw new InvalidOperationException("A cleanup-only resume must never synthesize."));
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => throw new InvalidOperationException(
                "A cleanup-only resume must never encode a part."),
        };
        BookWorkflow cleaner = ReadyWorkflow.Open(
            first.DataRoot, provider, analyzeRan: () => analyzed = true, encoder: encoder);

        ConversionRecoveryOffer? offer = cleaner.ReadSnapshot().Unfinished;
        Assert.NotNull(offer);
        Assert.Equal(ReadyWorkflow.ConversionId, offer.ConversionId);
        // The marker kept the conversion identity only: the snapshot that held the book's names
        // and counts is gone with the rest of the tree.
        Assert.Equal("", offer.BookFileName);
        Assert.Equal("", offer.BookStem);
        Assert.Equal(0, offer.TotalChunks);
        Assert.Equal(ConversionFinalizeState.Finalized, offer.FinalizeState);
        Assert.Null(offer.CleanupProblem);
        Assert.True(cleaner.ReadSnapshot().Unfinished is not null);

        await cleaner.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, cleaner.ReadSnapshot().Conversion.Phase);
        Assert.False(analyzed);
        Assert.Empty(provider.Requests);
        Assert.Equal(0, provider.CatalogCalls);
        Assert.Empty(encoder.Requests);
        Assert.False(Directory.Exists(workRoot));

        // The committed outputs and both metadata copies are exactly what finalization wrote.
        (byte[] audioAfter, byte[] parentAfter) = ConversionTestSupport.MetadataCopies(first);
        Assert.Equal(audioBefore, audioAfter);
        Assert.Equal(parentBefore, parentAfter);
        ConversionTestSupport.AssertPartsUnchanged(partsBefore, folder);

        // With nothing offered, a second attempt refuses without touching or recreating anything.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cleaner.ResumeConversionAsync(CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => cleaner.DiscardUnfinishedConversion());
        BookWorkflow third = ReadyWorkflow.Open(first.DataRoot, provider);
        Assert.False(third.ReadSnapshot().Unfinished is not null);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => third.ResumeConversionAsync(CancellationToken.None));
        Assert.False(Directory.Exists(workRoot));
        Assert.Equal(partsBefore.Count, Directory.GetFiles(folder, "*.opus").Length);
    }

    [Fact]
    public async Task A21_A28_a_cleanup_that_cannot_delete_is_pending_still_offered_and_still_blocks_a_new_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-pending");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;
        string folder = ConversionTestSupport.BookFolder(ready);

        // Leave the finalized pair on disk, then hold one native file so the delete must fail.
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);
        (byte[] audioBefore, byte[] parentBefore) = ConversionTestSupport.MetadataCopies(ready);
        Dictionary<string, (string Hash, DateTime Written)> partsBefore =
            ConversionTestSupport.PartState(folder);
        string lockedPath = ConversionWorkTree.Open(workRoot).NativeAudio("chunk-000000", "mp3");
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        Assert.Equal(ConversionFinalizeState.Finalized, workflow.ReadSnapshot().Unfinished!.FinalizeState);

        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
                () => workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

            Assert.Equal(ConversionStage.Cleanup, failure.Stage);
            Assert.Contains("remains", failure.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocks", failure.Reason, StringComparison.OrdinalIgnoreCase);

            ConversionStatus status = workflow.ReadSnapshot().Conversion;
            Assert.Equal(ConversionPhase.CleanupPending, status.Phase);
            Assert.Equal(ConversionStage.Cleanup, status.Stage);
            Assert.NotNull(status.Failure);
            Assert.Equal(failure.Reason, status.Failure!.Reason);

            // The offer stays, naming the recorded problem, and the book stays locked.
            ConversionRecoveryOffer offer = Assert.IsType<ConversionRecoveryOffer>(workflow.ReadSnapshot().Unfinished);
            Assert.Equal(ConversionFinalizeState.Finalized, offer.FinalizeState);
            Assert.False(string.IsNullOrWhiteSpace(offer.CleanupProblem));
            Assert.Contains("could not be deleted", offer.CleanupProblem!, StringComparison.Ordinal);

            // Every committed output is untouched, and a new book is refused.
            (byte[] audioPending, byte[] parentPending) = ConversionTestSupport.MetadataCopies(ready);
            Assert.Equal(audioBefore, audioPending);
            Assert.Equal(parentBefore, parentPending);
            ConversionTestSupport.AssertPartsUnchanged(partsBefore, folder);
            Assert.Throws<InvalidOperationException>(() => workflow.Import(ready.EpubPath));
            BookWorkflow fresh = ReadyWorkflow.Open(ready.DataRoot, Scripted());
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => fresh.StartConversionAsync(CancellationToken.None));
            Assert.Equal(ReadyWorkflow.ConversionId, fresh.ReadSnapshot().Unfinished!.ConversionId);
        }

        // Releasing the lock makes the retry finish: the tree goes, the outputs stay.
        await workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);
        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(workRoot));
        (byte[] audioDone, byte[] parentDone) = ConversionTestSupport.MetadataCopies(ready);
        Assert.Equal(audioBefore, audioDone);
        Assert.Equal(parentBefore, parentDone);
        ConversionTestSupport.AssertPartsUnchanged(partsBefore, folder);

        // A fresh import now succeeds.
        Assert.NotNull(workflow.Import(ready.EpubPath));
        Assert.Equal(ConversionPhase.Idle, workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public async Task A21_a_completed_book_never_resumes_re_exports_or_restarts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-completed-terminal");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        var encoder = new ScriptedOpusEncoder();
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, _, _) => throw new InvalidOperationException("A completed book must never synthesize again."));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, encoder: encoder);

        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.False(reopened.ReadSnapshot().Unfinished is not null);
        Assert.Equal(ConversionPhase.Idle, reopened.ReadSnapshot().Conversion.Phase);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => reopened.DiscardUnfinishedConversion());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reopened.StartConversionAsync(CancellationToken.None));

        Assert.Empty(provider.Requests);
        Assert.Empty(encoder.Requests);
        Assert.Equal(0, provider.CatalogCalls);
    }

    [Fact]
    public async Task A28_discard_in_cleanup_pending_removes_only_the_pending_tree_and_keeps_protected_paths()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-discard-protected");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;
        string workParent = Path.Combine(ready.DataRoot, "work");
        string folder = ConversionTestSupport.BookFolder(ready);
        string booksParent = Path.Combine(ready.DataRoot, "books");

        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);
        (byte[] audioBefore, byte[] parentBefore) = ConversionTestSupport.MetadataCopies(ready);
        Dictionary<string, (string Hash, DateTime Written)> partsBefore =
            ConversionTestSupport.PartState(folder);
        string lockedPath = ConversionWorkTree.Open(workRoot).NativeAudio("chunk-000000", "mp3");
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionFailedException blocked = await Assert.ThrowsAsync<ConversionFailedException>(
                () => workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));
            Assert.Equal(ConversionStage.Cleanup, blocked.Stage);
        }

        // Seed everything a discard must never touch.
        string sourceEpub = Path.Combine(caseDirectory, "protected.epub");
        File.Copy(ready.EpubPath, sourceEpub);
        string customVoice = Path.Combine(ready.DataRoot, "voices", "custom", "pack.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(customVoice)!);
        File.WriteAllText(customVoice, "voice");
        string model = Path.Combine(ready.DataRoot, "models", "model.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        File.WriteAllText(model, "model");
        string unrelatedWork = Path.Combine(workParent, "not-a-conversion");
        Directory.CreateDirectory(unrelatedWork);
        File.WriteAllText(Path.Combine(unrelatedWork, "keep.txt"), "keep");
        string unrelatedBookFile = Path.Combine(booksParent, "keep.txt");
        File.WriteAllText(unrelatedBookFile, "keep");
        var protectedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [sourceEpub] = ConversionTestSupport.Sha256OfFile(sourceEpub),
            [customVoice] = ConversionTestSupport.Sha256OfFile(customVoice),
            [model] = ConversionTestSupport.Sha256OfFile(model),
            [Path.Combine(unrelatedWork, "keep.txt")] = ConversionTestSupport.Sha256OfFile(
                Path.Combine(unrelatedWork, "keep.txt")),
            [unrelatedBookFile] = ConversionTestSupport.Sha256OfFile(unrelatedBookFile),
            [BookOutput.AudioMetadataPath(booksParent, Path.GetFileName(folder))] =
                ConversionTestSupport.Sha256OfFile(
                    BookOutput.AudioMetadataPath(booksParent, Path.GetFileName(folder))),
            [BookOutput.ParentMetadataPath(booksParent, Path.GetFileName(folder))] =
                ConversionTestSupport.Sha256OfFile(
                    BookOutput.ParentMetadataPath(booksParent, Path.GetFileName(folder))),
        };
        foreach (string part in Directory.GetFiles(folder, "*.opus"))
            protectedFiles[part] = ConversionTestSupport.Sha256OfFile(part);

        // Only the pending conversion is ever offered.
        Assert.Equal(ReadyWorkflow.ConversionId, workflow.ReadSnapshot().Unfinished!.ConversionId);

        workflow.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(workRoot));
        Assert.True(Directory.Exists(unrelatedWork));
        foreach ((string path, string hash) in protectedFiles)
        {
            Assert.True(File.Exists(path), path);
            Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(path));
        }
        (byte[] audioAfter, byte[] parentAfter) = ConversionTestSupport.MetadataCopies(ready);
        Assert.Equal(audioBefore, audioAfter);
        Assert.Equal(parentBefore, parentAfter);
        ConversionTestSupport.AssertPartsUnchanged(partsBefore, folder);

        // A discard never classifies a plain directory as deletable, and the import works again.
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(unrelatedWork, "keep.txt")));
        Assert.NotNull(workflow.Import(ready.EpubPath));
    }

    [Fact]
    public async Task A28_deletion_is_gated_by_the_records_own_identity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cleanup-identity-scope");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;
        string workParent = Path.Combine(ready.DataRoot, "work");
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);

        // A plain directory with no record at all is never offered and never deleted.
        string plain = Path.Combine(workParent, "plain-notes");
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(plain, "keep.txt"), "keep");

        // A directory whose recovery.json names a different conversion id than its folder.
        string foreignId = "77777777-7777-4777-8777-777777777777";
        string mismatched = Path.Combine(workParent, foreignId);
        WorkTreeCapture.CopyDirectory(workRoot, mismatched);

        // A marker-only tree whose recorded metadata paths name another conversion's book folder.
        string otherId = "88888888-8888-4888-8888-888888888888";
        string misdirected = Path.Combine(workParent, otherId);
        WorkTreeCapture.CopyDirectory(workRoot, misdirected);
        File.Delete(ConversionWorkTree.Open(misdirected).Snapshot);
        string misdirectedRecovery = ConversionWorkTree.Open(misdirected).Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(misdirectedRecovery);
        recovery["conversion_id"] = otherId;
        string otherFolder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        recovery["finalization"]!["audio_metadata_path"] = BookOutput.RelativeAudioMetadataPath(otherFolder);
        recovery["finalization"]!["parent_metadata_path"] = BookOutput.RelativeParentMetadataPath(otherFolder);
        ConversionTestSupport.WriteJson(misdirectedRecovery, recovery);

        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        Assert.Equal(ReadyWorkflow.ConversionId, workflow.ReadSnapshot().Unfinished!.ConversionId);

        await workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(workRoot));
        Assert.True(File.Exists(Path.Combine(plain, "keep.txt")));
        Assert.True(File.Exists(ConversionWorkTree.Open(mismatched).Recovery));
        Assert.True(File.Exists(ConversionWorkTree.Open(mismatched).Snapshot));
        Assert.True(File.Exists(ConversionWorkTree.Open(misdirected).Recovery));

        // The mismatched pair keeps its snapshot, so it is still a (rejected) candidate for
        // nothing: a discard has no offer and refuses without deleting either directory.
        Assert.Throws<InvalidOperationException>(() => workflow.DiscardUnfinishedConversion());
        Assert.True(File.Exists(ConversionWorkTree.Open(mismatched).Snapshot));
        Assert.True(File.Exists(ConversionWorkTree.Open(misdirected).Recovery));
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
}
