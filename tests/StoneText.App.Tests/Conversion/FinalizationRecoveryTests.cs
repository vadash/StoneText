using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Finalization over real directories and real metadata files: a metadata copy that cannot be
/// written leaves the other copy committed, the record honest, and Resume writing only the
/// missing copy; a foreign file with different bytes is never overwritten, while the conversion's
/// own stale copy is; a changed part stops the phase before either copy; the copy beside the
/// audio and the copy above the book folder stay independent. The blocked-copy theory below is the
/// one proof that the two committed copies carry identical bytes: it forces each write to fail on
/// its own, so the equality is observed at the phase that writes them.
/// </summary>
public sealed class FinalizationRecoveryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_blocked_metadata_copy_keeps_the_other_copy_and_resume_writes_only_the_missing_one(
        bool blockParent)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(
            blockParent ? "finalize-parent-blocked" : "finalize-audio-blocked");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string blocked = blockParent ? ParentCopy(ready) : AudioCopy(ready);
        string committed = blockParent ? AudioCopy(ready) : ParentCopy(ready);
        Directory.CreateDirectory(Path.Combine(BooksParent(ready), Folder));
        // The blocked copy path is a directory, so one write fails while the other copy commits.
        Directory.CreateDirectory(blocked);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(Directory.Exists(blocked));
        Assert.True(File.Exists(committed));
        JsonNode finalization = FinalizationOf(ready);
        Assert.Equal(blockParent, finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.Equal(!blockParent, finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());
        Assert.Null(RecoveryNode(ready)["failure"]);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        Assert.Equal(8, Directory.GetFiles(ready.Tree.Native, "*.mp3").Length);

        byte[] committedBytes = File.ReadAllBytes(committed);
        Dictionary<string, (string Hash, DateTime Written)> partsBefore = PartState(ready);
        Directory.Delete(blocked);

        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        using var finalized = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "finalized-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, finalized.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(encoder.Requests);
        Assert.Equal(committedBytes, File.ReadAllBytes(committed));
        Assert.True(File.Exists(blocked));
        Assert.Equal(committedBytes, File.ReadAllBytes(blocked));
        Assert.True(
            ConversionTestSupport.ReadNode(ConversionWorkTree.Open(finalized.CopyRoot).Recovery)
                ["finalization"]!["finalize_complete"]!.GetValue<bool>());
        AssertPartsUnchanged(partsBefore, ready);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Existing_parent_metadata_with_different_bytes_is_never_overwritten()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-parent-foreign");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        Directory.CreateDirectory(BooksParent(ready));
        byte[] foreign = Encoding.UTF8.GetBytes("{\"foreign\":true}");
        File.WriteAllBytes(ParentCopy(ready), foreign);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Contains("above the book folder", failure.Reason, StringComparison.Ordinal);
        Assert.Contains(ParentCopy(ready), failure.Reason, StringComparison.Ordinal);
        Assert.Contains("never overwritten", failure.Reason, StringComparison.Ordinal);
        Assert.Equal(foreign, File.ReadAllBytes(ParentCopy(ready)));
        JsonNode finalization = FinalizationOf(ready);
        Assert.True(finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());

        File.Delete(ParentCopy(ready));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(ready.Tree.Root));
        byte[] committed = File.ReadAllBytes(AudioCopy(ready));
        using JsonDocument inner = JsonDocument.Parse(committed);
        using JsonDocument parent = JsonDocument.Parse(File.ReadAllBytes(ParentCopy(ready)));
        Assert.Equal(ReadyWorkflow.ConversionId, inner.RootElement.GetProperty("conversion_id").GetString());
        Assert.Equal(ReadyWorkflow.ConversionId, parent.RootElement.GetProperty("conversion_id").GetString());
    }

    [Fact]
    public async Task The_parent_copy_survives_deleting_the_audio_folder_and_same_stem_books_stay_distinct()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-parent-survives");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);

        byte[] parentBytes = File.ReadAllBytes(ParentCopy(ready));
        Directory.Delete(Path.Combine(BooksParent(ready), Folder), recursive: true);
        Assert.False(Directory.Exists(Path.Combine(BooksParent(ready), Folder)));
        Assert.Equal(parentBytes, File.ReadAllBytes(ParentCopy(ready)));

        using (JsonDocument metadata = JsonDocument.Parse(parentBytes))
        {
            JsonElement root = metadata.RootElement;
            Assert.Equal(ExportedBookMetadata.CurrentSchemaVersion, root.GetProperty("schema_version").GetInt32());
            Assert.Equal(ReadyWorkflow.ConversionId, root.GetProperty("conversion_id").GetString());
            Assert.NotEmpty(root.GetProperty("parts").EnumerateArray());
        }

        string otherId = "99999999-9999-4999-8999-999999999999";
        string otherParent = BookOutput.ParentMetadataPath(
            BooksParent(ready), BookOutput.FolderName("ready", otherId));
        Assert.NotEqual(ParentCopy(ready), otherParent);
        byte[] foreign = Encoding.UTF8.GetBytes("{\"foreign\":true}");
        File.WriteAllBytes(otherParent, foreign);
        Assert.Equal(foreign, File.ReadAllBytes(otherParent));
        Assert.Equal(parentBytes, File.ReadAllBytes(ParentCopy(ready)));
    }

    [Fact]
    public async Task A_missing_voice_blocks_only_new_synthesis_and_committed_audio_finalizes_offline()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-offline");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 8);
        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(8, ready.Workflow.ReadSnapshot().Conversion.CompletedChunks);
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            (request, _, _) => throw new InvalidOperationException(
                "A resume with every chunk committed must not synthesize."));

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        using var finalized = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "finalized-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, finalized.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(provider.Requests);
        Assert.Equal(0, provider.CatalogCalls);
        Assert.True(File.Exists(AudioCopy(ready)));
        Assert.True(File.Exists(ParentCopy(ready)));
        Assert.Equal(8, Directory.GetFiles(ConversionWorkTree.Open(finalized.CopyRoot).Native, "*.mp3").Length);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Discard_during_finalization_removes_only_the_owned_work_tree()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-discard");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;
        string booksParent = BooksParent(ready);
        string epubPath = ready.EpubPath;
        // The parent copy path is a directory, so the start run fails after the audio copy commits.
        Directory.CreateDirectory(ParentCopy(ready));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        JsonNode finalization = FinalizationOf(ready);
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());

        string customVoice = Path.Combine(ready.DataRoot, "voices", "custom", "pack.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(customVoice)!);
        File.WriteAllText(customVoice, "voice");
        string otherFolder = BookOutput.FolderName("other", "99999999-9999-4999-8999-999999999999");
        string otherAudio = Path.Combine(booksParent, otherFolder, "000100.opus");
        Directory.CreateDirectory(Path.GetDirectoryName(otherAudio)!);
        File.WriteAllText(otherAudio, "other audio");
        string otherMetadata = BookOutput.ParentMetadataPath(booksParent, otherFolder);
        File.WriteAllText(otherMetadata, "{\"other\":true}");
        string audioCopy = AudioCopy(ready);
        byte[] committedMetadata = File.ReadAllBytes(audioCopy);
        var protectedFiles = new Dictionary<string, string>
        {
            [epubPath] = ConversionTestSupport.Sha256OfFile(epubPath),
            [customVoice] = ConversionTestSupport.Sha256OfFile(customVoice),
            [otherAudio] = ConversionTestSupport.Sha256OfFile(otherAudio),
            [otherMetadata] = ConversionTestSupport.Sha256OfFile(otherMetadata),
        };

        ready.Workflow.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(workRoot));
        Assert.False(File.Exists(ConversionWorkTree.Open(workRoot).Snapshot));
        Assert.False(File.Exists(ConversionWorkTree.Open(workRoot).Recovery));
        foreach ((string path, string hash) in protectedFiles)
        {
            Assert.True(File.Exists(path), path);
            Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(path));
        }
        Assert.True(Directory.Exists(Path.Combine(booksParent, Folder)));
        Assert.True(File.Exists(audioCopy));
        Assert.Equal(committedMetadata, File.ReadAllBytes(audioCopy));
        Assert.False(ready.Workflow.ReadSnapshot().Unfinished is not null);
        Assert.Null(ready.Workflow.ReadSnapshot().Unfinished);

        var imported = ready.Workflow.Import(epubPath);
        Assert.NotNull(imported);
        Assert.Equal(ConversionPhase.Idle, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public void A_changed_part_stops_finalization_before_either_metadata_copy_is_written()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-changed-part");
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            [ChapterPartPlannerTests.Chunk(0, 0, 100)]);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        PlannedPart planned = Assert.Single(plan.Parts);
        string folder = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        string booksParent = Path.Combine(caseDirectory, "books");
        string bookDirectory = Path.Combine(booksParent, folder);
        Directory.CreateDirectory(bookDirectory);
        File.WriteAllBytes(Path.Combine(bookDirectory, planned.FileName), [1, 2, 3]);
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(caseDirectory).Recovery,
            snapshot.ConversionId,
            "snapshot-sha",
            parts:
            [
                new RecoveryPart(
                    planned.FileName,
                    BookOutput.RelativeAudioPath(folder, planned.FileName),
                    planned.ChapterOrdinal,
                    planned.SpineIndex,
                    planned.PartIndex,
                    planned.PartCount,
                    planned.TrackNumber,
                    OpusExportPolicy.Identity(snapshot.OutputPolicy),
                    [.. planned.Chunks.Select(chunk => new RecoveryPartInput(chunk.ChunkId, chunk.Index, chunk.TextSha256))],
                    new string('b', 64),
                    new RecoveryPartFormat("ogg_opus", "opus", 48000, 1, 48000, 7),
                    1.5),
            ]);

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => ConversionFinalization.Run(snapshot, plan, booksParent, recovery));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(planned.FileName, failure.PartFileName);
        Assert.False(File.Exists(BookOutput.AudioMetadataPath(booksParent, folder)));
        Assert.False(File.Exists(BookOutput.ParentMetadataPath(booksParent, folder)));
        Assert.Null(recovery.Finalization);
    }

    [Fact]
    public async Task A_reencoded_part_lets_resume_replace_the_conversions_own_stale_metadata_copy()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-own-stale-copy");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string booksParent = BooksParent(ready);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        // The parent copy path is a directory, so the start run fails after the inner copy commits.
        Directory.CreateDirectory(ParentCopy(ready));

        ConversionFailedException blocked = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, blocked.Stage);
        byte[] committed = File.ReadAllBytes(AudioCopy(ready));
        Assert.Equal(
            ConversionTestSupport.Sha256Of(committed),
            FinalizationOf(ready)["content_sha256"]!.GetValue<string>());
        double durationBefore = PartDuration(committed, "000100.opus");

        // A part that no longer matches its record is re-encoded on resume, so the rebuilt
        // metadata differs from the copy the first attempt committed.
        string changed = Path.Combine(booksParent, folder, "000100.opus");
        File.WriteAllBytes(changed, Encoding.UTF8.GetBytes("corrupt part"));
        Directory.Delete(ParentCopy(ready));

        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) => ScriptedOpusEncoder.WritePart(
                request,
                request.SourceAudioPaths.Sum(path => ConversionTestSupport.MeasuredDurationOf(path))
                    + ScriptedOpusEncoder.GapSecondsOf(request)
                    + CommittedAudio.DurationToleranceSeconds / 2),
        };
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        using var finalized = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "finalized-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, finalized.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Single(encoder.Requests);
        Assert.Equal("000100", encoder.Requests[0].Title);
        byte[] audioCopy = File.ReadAllBytes(AudioCopy(ready));
        Assert.NotEqual(committed, audioCopy);
        JsonNode finalization = ConversionTestSupport.ReadNode(
            ConversionWorkTree.Open(finalized.CopyRoot).Recovery)["finalization"]!;
        Assert.True(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.Equal(ConversionTestSupport.Sha256Of(audioCopy), finalization["content_sha256"]!.GetValue<string>());
        Assert.Equal(durationBefore + CommittedAudio.DurationToleranceSeconds / 2, PartDuration(audioCopy, "000100.opus"), 9);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task A_second_reencode_generation_still_recognizes_the_conversions_own_stale_metadata()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-own-stale-second-generation");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        // The parent copy path is a directory, so the start run fails after the inner copy commits.
        Directory.CreateDirectory(ParentCopy(ready));

        ConversionFailedException blocked = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, blocked.Stage);
        byte[] first = File.ReadAllBytes(AudioCopy(ready));
        Assert.Equal(
            ConversionTestSupport.Sha256Of(first),
            FinalizationOf(ready)["content_sha256"]!.GetValue<string>());
        double firstPartBefore = PartDuration(first, "000100.opus");
        double secondPartBefore = PartDuration(first, "000200.opus");
        string folder = Path.Combine(BooksParent(ready), Folder);

        // First re-encode generation: part A measures within the one tolerance of its members, so
        // it is accepted and the rebuilt metadata differs from the copy the start attempt
        // committed while the parent copy stays blocked.
        File.WriteAllBytes(Path.Combine(folder, "000100.opus"), Encoding.UTF8.GetBytes("corrupt part A"));
        Directory.CreateDirectory(ParentCopy(ready));
        var firstEncoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) => ScriptedOpusEncoder.WritePart(
                request,
                request.SourceAudioPaths.Sum(path => ConversionTestSupport.MeasuredDurationOf(path))
                    + ScriptedOpusEncoder.GapSecondsOf(request)
                    + CommittedAudio.DurationToleranceSeconds / 2),
        };
        BookWorkflow firstResume = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: firstEncoder);
        ConversionFailedException stillBlocked = await Assert.ThrowsAsync<ConversionFailedException>(
            () => firstResume.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, stillBlocked.Stage);
        Assert.Single(firstEncoder.Requests);
        Assert.Equal("000100", firstEncoder.Requests[0].Title);
        byte[] second = File.ReadAllBytes(AudioCopy(ready));
        Assert.NotEqual(first, second);
        JsonNode intermediate = FinalizationOf(ready);
        Assert.False(intermediate["finalize_complete"]!.GetValue<bool>());
        Assert.True(intermediate["audio_copy_committed"]!.GetValue<bool>());
        Assert.False(intermediate["parent_copy_committed"]!.GetValue<bool>());
        // The intermediate record still carries the first attempt's hash. Ownership must not
        // depend on it: the inner copy is now a generation no recorded hash names.
        Assert.Equal(
            ConversionTestSupport.Sha256Of(first),
            intermediate["content_sha256"]!.GetValue<string>());
        Assert.Equal(firstPartBefore + CommittedAudio.DurationToleranceSeconds / 2, PartDuration(second, "000100.opus"), 9);

        // Second re-encode generation: part B again measures within the tolerance of its members,
        // and the unblocked resume must replace the H2 inner copy because its parsed document
        // names this conversion. Part A stays valid, so reuse never re-encodes it.
        File.WriteAllBytes(Path.Combine(folder, "000200.opus"), Encoding.UTF8.GetBytes("corrupt part B"));
        Directory.Delete(ParentCopy(ready));
        var secondEncoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) => ScriptedOpusEncoder.WritePart(
                request,
                request.SourceAudioPaths.Sum(path => ConversionTestSupport.MeasuredDurationOf(path))
                    + ScriptedOpusEncoder.GapSecondsOf(request)
                    + CommittedAudio.DurationToleranceSeconds / 2),
        };
        BookWorkflow secondResume = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: secondEncoder);
        using var finalized = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "finalized-work"));
        ConversionFailedException? resumedFailure = null;
        try
        {
            await secondResume.ResumeConversionAsync(
                CancellationToken.None, finalized.AtFinalized).WaitAsync(Wait);
        }
        catch (ConversionFailedException failure)
        {
            resumedFailure = failure;
        }

        Assert.Null(resumedFailure);
        Assert.Equal(ConversionPhase.Completed, secondResume.ReadSnapshot().Conversion.Phase);
        Assert.Single(secondEncoder.Requests);
        Assert.Equal("000200", secondEncoder.Requests[0].Title);
        byte[] audioCopy = File.ReadAllBytes(AudioCopy(ready));
        Assert.NotEqual(second, audioCopy);
        JsonNode recovery = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(finalized.CopyRoot).Recovery);
        JsonNode finalization = recovery["finalization"]!;
        Assert.True(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.Equal(ConversionTestSupport.Sha256Of(audioCopy), finalization["content_sha256"]!.GetValue<string>());
        Assert.Equal(firstPartBefore + CommittedAudio.DurationToleranceSeconds / 2, PartDuration(audioCopy, "000100.opus"), 9);
        Assert.Equal(secondPartBefore + CommittedAudio.DurationToleranceSeconds / 2, PartDuration(audioCopy, "000200.opus"), 9);
        Assert.Null(recovery["failure"]);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    private static double PartDuration(byte[] metadata, string partFileName)
    {
        using JsonDocument document = JsonDocument.Parse(metadata);
        return document.RootElement.GetProperty("parts").EnumerateArray()
            .Single(part => part.GetProperty("file_name").GetString() == partFileName)
            .GetProperty("duration_seconds").GetDouble();
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string Folder => BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);

    private static string BooksParent(ReadyWorkflow ready) => Path.Combine(ready.DataRoot, "books");

    private static string AudioCopy(ReadyWorkflow ready) =>
        BookOutput.AudioMetadataPath(BooksParent(ready), Folder);

    private static string ParentCopy(ReadyWorkflow ready) =>
        BookOutput.ParentMetadataPath(BooksParent(ready), Folder);

    private static JsonNode RecoveryNode(ReadyWorkflow ready) =>
        ConversionTestSupport.ReadNode(ready.Tree.Recovery);

    private static JsonNode FinalizationOf(ReadyWorkflow ready) => RecoveryNode(ready)["finalization"]!;

    private static Dictionary<string, (string Hash, DateTime Written)> PartState(ReadyWorkflow ready)
    {
        string folder = Path.Combine(BooksParent(ready), Folder);
        return Directory.GetFiles(folder, "*.opus")
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path)!,
                path => (ConversionTestSupport.Sha256OfFile(path), File.GetLastWriteTimeUtc(path)));
    }

    private static void AssertPartsUnchanged(
        Dictionary<string, (string Hash, DateTime Written)> before, ReadyWorkflow ready)
    {
        string folder = Path.Combine(BooksParent(ready), Folder);
        foreach ((string name, (string hash, DateTime written)) in before)
        {
            string path = Path.Combine(folder, name);
            Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        }
    }
}
