using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The finalization seam over real work trees: an interrupted export resumes offline, writes both
/// metadata copies, and reports finalized; a finalized conversion resumes without touching any
/// committed output. The metadata record is asserted as exported provenance, never as a pointer
/// back into the work tree. Byte identity of the two copies is proven by
/// <see cref="FinalizationRecoveryTests"/>.
/// </summary>
public sealed class FinalizationWorkflowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task An_interrupted_export_resumes_offline_and_finalizes_both_metadata_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-resume");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) =>
            {
                entered.TrySetResult();
                release.Task.Wait(Wait, CancellationToken.None);
                cancellation.ThrowIfCancellationRequested();
                return ScriptedOpusEncoder.WritePart(request, 0.25);
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        var allChunks = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.TotalChunks > 0
            && report.CompletedChunks == report.TotalChunks);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, allChunks);
        await Task.WhenAll(allChunks.Signalled, entered.Task).WaitAsync(Wait);
        ready.Workflow.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));

        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Empty(ConversionTestSupport.PartFiles(ready));
        string[] nativeBefore = NativeAudioHashes(ready.Tree);
        Assert.Equal(10, nativeBefore.Length);

        var provider = new FailingProvider();
        var resumeEncoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, encoder: resumeEncoder);
        // The resume re-exports the two missing parts, finalizes, and cleans up; the tree is
        // copied aside at the finalized report so the record and native audio stay assertable.
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(2, resumeEncoder.Requests.Count);
        Assert.Equal(nativeBefore, NativeAudioHashes(ConversionWorkTree.Open(completed.CopyRoot)));
        Assert.False(Directory.Exists(ready.Tree.Root));

        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folder);
        string parentCopy = BookOutput.ParentMetadataPath(booksParent, folder);
        Assert.True(File.Exists(audioCopy));
        Assert.True(File.Exists(parentCopy));
        byte[] metadataBytes = File.ReadAllBytes(audioCopy);

        JsonNode recovery = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        Assert.Equal("finalize", recovery["phase"]!.GetValue<string>());
        Assert.Null(recovery["failure"]);
        JsonNode finalization = recovery["finalization"]!;
        Assert.True(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());
        Assert.True(finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.True(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.Equal(BookOutput.RelativeAudioMetadataPath(folder), finalization["audio_metadata_path"]!.GetValue<string>());
        Assert.Equal(BookOutput.RelativeParentMetadataPath(folder), finalization["parent_metadata_path"]!.GetValue<string>());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(metadataBytes)),
            finalization["content_sha256"]!.GetValue<string>());

        string metadataText = System.Text.Encoding.UTF8.GetString(metadataBytes);
        Assert.DoesNotContain(ready.DataRoot, metadataText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ready.Tree.Root, metadataText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("native/", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain(".mp3", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain(".tmp", metadataText, StringComparison.Ordinal);

        using JsonDocument metadata = JsonDocument.Parse(metadataBytes);
        JsonElement root = metadata.RootElement;
        JsonNode snapshot = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Snapshot);
        Assert.Equal(2, root.GetProperty("schema_version").GetInt32());
        Assert.Equal(ReadyWorkflow.ConversionId, root.GetProperty("conversion_id").GetString());

        JsonElement source = root.GetProperty("source");
        Assert.Equal("ready.epub", source.GetProperty("file_name").GetString());
        Assert.Equal("ready", source.GetProperty("book_stem").GetString());
        Assert.Equal(
            snapshot["book"]!["source_sha256"]!.GetValue<string>(),
            source.GetProperty("source_sha256").GetString());

        JsonElement[] chapters = root.GetProperty("chapters").EnumerateArray().ToArray();
        Assert.Equal([0, 1], chapters.Select(chapter => chapter.GetProperty("spine_index").GetInt32()).ToArray());
        Assert.Equal(
            ["Ignored Heading", "Ignored Heading"],
            chapters.Select(chapter => chapter.GetProperty("title").GetString()!).ToArray());
        Assert.All(chapters, chapter => Assert.Equal(
            ["included", "spine_index", "title"],
            chapter.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()));
        Assert.All(chapters, chapter => Assert.True(chapter.GetProperty("included").GetBoolean()));

        JsonElement character = Assert.Single(root.GetProperty("characters").EnumerateArray().ToArray());
        Assert.Equal("1", character.GetProperty("character_id").GetString());
        Assert.Equal("Tom", character.GetProperty("display_name").GetString());
        Assert.Empty(character.GetProperty("aliases").EnumerateArray());
        Assert.Equal(
            ["1"],
            character.GetProperty("original_ids").EnumerateArray().Select(id => id.GetString()!).ToArray());
        Assert.Equal(1, character.GetProperty("passage_count").GetInt32());

        JsonElement[] assignments = root.GetProperty("assignments").EnumerateArray().ToArray();
        // Every cast row is exported, the two fixed fallback rows included: they hold the offline
        // provider's gendered voices, every other row holds an Edge voice.
        Assert.Equal(
            ["narrator", "fallback-female", "fallback-male", "unknown-speaker", "1"],
            assignments.Select(assignment => assignment.GetProperty("role").GetString()!).ToArray());
        Assert.Equal(
            [EdgeProvider.ProviderId, ScriptedProviderDescriptions.WavProviderId,
                ScriptedProviderDescriptions.WavProviderId, EdgeProvider.ProviderId, EdgeProvider.ProviderId],
            assignments.Select(assignment => assignment.GetProperty("provider").GetString()!).ToArray());
        Assert.All(assignments, assignment =>
            Assert.Equal("manual", assignment.GetProperty("provenance").GetString()));
        Assert.Equal(
            [ReadyBook.NarratorVoice, ScriptedProviderDescriptions.FemaleFallbackVoice,
                ScriptedProviderDescriptions.MaleFallbackVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice],
            assignments.Select(assignment => assignment.GetProperty("voice_id").GetString()!).ToArray());
        JsonElement narrator = assignments.Single(
            assignment => assignment.GetProperty("role").GetString() == "narrator");
        Assert.Equal(ReadyBook.NarratorVoice, narrator.GetProperty("voice_id").GetString());

        JsonElement casting = root.GetProperty("casting");
        Assert.True(casting.GetProperty("us").GetBoolean());
        Assert.True(casting.GetProperty("uk").GetBoolean());
        Assert.False(casting.GetProperty("other").GetBoolean());

        RecoveryPart[] recorded = ConversionTestSupport.RecordedPartsFrom(completed.CopyRoot);
        JsonElement[] exported = root.GetProperty("parts").EnumerateArray().ToArray();
        Assert.Equal(recorded.Select(part => part.FileName), exported.Select(part => part.GetProperty("file_name").GetString()));
        for (int index = 0; index < exported.Length; index++)
        {
            JsonElement part = exported[index];
            Assert.Equal(recorded[index].TrackNumber, part.GetProperty("track_number").GetInt32());
            Assert.Equal(recorded[index].PartIndex, part.GetProperty("part_index").GetInt32());
            Assert.Equal(recorded[index].PartCount, part.GetProperty("part_count").GetInt32());
            Assert.Equal(recorded[index].ChapterOrdinal, part.GetProperty("chapter_ordinal").GetInt32());
            Assert.Equal(
                recorded[index].Inputs.Select(input => input.ChunkId),
                part.GetProperty("chunk_ids").EnumerateArray().Select(chunk => chunk.GetString()));
            Assert.True(part.GetProperty("duration_seconds").GetDouble() > 0);

            JsonElement audio = part.GetProperty("audio");
            Assert.Equal("ogg_opus", audio.GetProperty("container").GetString());
            Assert.Equal("opus", audio.GetProperty("codec").GetString());
            Assert.Equal(48000, audio.GetProperty("sample_rate_hz").GetInt32());
            Assert.Equal(1, audio.GetProperty("channels").GetInt32());
            Assert.Equal(48000, audio.GetProperty("nominal_bitrate_bps").GetInt32());

            JsonElement policy = part.GetProperty("output_policy");
            Assert.Equal("ogg_opus", policy.GetProperty("container").GetString());
            Assert.Equal("vbr", policy.GetProperty("rate_control").GetString());
            Assert.Equal("mono", policy.GetProperty("channels").GetString());
            Assert.Equal(48000, policy.GetProperty("nominal_bitrate_bps").GetInt32());
            Assert.Equal(7, policy.GetProperty("compression_level").GetInt32());
            Assert.Equal("numeric", policy.GetProperty("naming_scheme").GetString());
            Assert.Equal(6, policy.GetProperty("naming_width").GetInt32());
            Assert.Equal(100, policy.GetProperty("chapter_step").GetInt32());
        }
    }

    [Fact]
    public async Task Resuming_a_finalized_conversion_cleans_up_without_re_export_or_resynthesis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-cleanup-only");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());

        // Leave the finalized pair on disk: the run completed, so its tree is put back.
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);

        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folder);
        string parentCopy = BookOutput.ParentMetadataPath(booksParent, folder);
        byte[] audioMetadata = File.ReadAllBytes(audioCopy);
        byte[] parentMetadata = File.ReadAllBytes(parentCopy);
        Dictionary<string, (string Hash, DateTime Written)> audioParts =
            ConversionTestSupport.PartState(Path.Combine(booksParent, folder));
        Assert.Equal(2, audioParts.Count);

        var encoder = new ScriptedOpusEncoder();
        ScriptedProvider provider = Scripted();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, encoder: encoder);
        Assert.Equal(ConversionFinalizeState.Finalized, reopened.ReadSnapshot().Unfinished!.FinalizeState);

        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(encoder.Requests);
        Assert.Empty(provider.Requests);
        Assert.Equal(0, provider.CatalogCalls);
        Assert.Equal(audioMetadata, File.ReadAllBytes(audioCopy));
        Assert.Equal(parentMetadata, File.ReadAllBytes(parentCopy));
        ConversionTestSupport.AssertPartsUnchanged(audioParts, Path.Combine(booksParent, folder));
        Assert.False(Directory.Exists(ready.Tree.Root));
        Assert.Null(reopened.ReadSnapshot().Unfinished);
        Assert.Equal(
            ["000100.opus", "000200.opus"],
            ConversionTestSupport.ExportedParts(ready).Select(part => part.FileName).ToArray());
    }

    [Fact]
    public void Exported_metadata_records_the_plan_widened_naming_width_not_the_frozen_one()
    {
        OutputPolicy frozen = ChapterPartPlannerTests.DefaultPolicy();
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0), ChapterPartPlannerTests.Chapter(1)],
            [
                ChapterPartPlannerTests.Chunk(0, 0, 100),
                ChapterPartPlannerTests.Chunk(1, 1, 100),
            ],
            frozen with { NamingWidth = 1 });
        Assert.Equal(1, snapshot.OutputPolicy.NamingWidth);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal(3, plan.NamingWidth);
        Assert.Equal(["100.opus", "200.opus"], plan.Parts.Select(part => part.FileName).ToArray());
        Assert.All(plan.Parts, part => Assert.Equal(3, part.FileStem.Length));

        RecoveryPart[] recorded = Recorded(snapshot, plan);

        ExportedBookMetadata metadata = ExportedBookMetadata.Build(snapshot, plan, recorded);

        Assert.Equal(["100.opus", "200.opus"], metadata.Parts.Select(part => part.FileName).ToArray());
        Assert.All(metadata.Parts, part =>
        {
            Assert.Equal(3, part.OutputPolicy.NamingWidth);
            Assert.Equal(3, part.FileName[..^".opus".Length].Length);
        });
    }

    [Fact]
    public void Exported_metadata_carries_up_to_three_character_samples()
    {
        (ConversionSnapshot snapshot, PartPlan plan, RecoveryPart[] recorded) = TwoPartExport();
        snapshot = snapshot with
        {
            Characters =
            [
                new SnapshotCharacter(
                    "1",
                    "Tom",
                    [],
                    ["1"],
                    CastingPreference.Male,
                    7,
                    Samples: ["one", "two", "three", "four"]),
            ],
        };

        ExportedBookMetadata metadata = ExportedBookMetadata.Build(snapshot, plan, recorded);

        ExportedCharacter tom = Assert.Single(metadata.Characters);
        Assert.Equal(["one", "two", "three"], tom.Samples);
    }

    [Fact]
    public void The_gate_refuses_a_planned_part_the_export_record_does_not_name()
    {
        (ConversionSnapshot snapshot, PartPlan plan, RecoveryPart[] recorded) = TwoPartExport();

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => ExportedBookMetadata.Build(snapshot, plan, recorded[..1]));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(plan.Parts[1].FileName, failure.PartFileName);
        Assert.Equal(plan.Parts[1].SpineIndex, failure.ChapterSpineIndex);
    }

    [Fact]
    public void The_gate_refuses_an_export_record_part_the_plan_does_not_contain()
    {
        (ConversionSnapshot snapshot, PartPlan plan, RecoveryPart[] recorded) = TwoPartExport();
        RecoveryPart unplanned = recorded[0] with { FileName = "000300.opus" };

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => ExportedBookMetadata.Build(snapshot, plan, [.. recorded, unplanned]));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal("000300.opus", failure.PartFileName);
    }

    /// <summary>One chapter per planned part, with a recorded part for each planned part.</summary>
    private static (ConversionSnapshot Snapshot, PartPlan Plan, RecoveryPart[] Recorded) TwoPartExport()
    {
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0), ChapterPartPlannerTests.Chapter(1)],
            [
                ChapterPartPlannerTests.Chunk(0, 0, 100),
                ChapterPartPlannerTests.Chunk(1, 1, 100),
            ]);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        RecoveryPart[] recorded = Recorded(snapshot, plan);
        Assert.Equal(2, recorded.Length);
        return (snapshot, plan, recorded);
    }

    /// <summary>What the export records for the plan: its files, identities, and inputs as committed.</summary>
    private static RecoveryPart[] Recorded(ConversionSnapshot snapshot, PartPlan plan)
    {
        string folderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        return [.. plan.Parts.Select(part => new RecoveryPart(
            part.FileName,
            BookOutput.RelativeAudioPath(folderName, part.FileName),
            part.ChapterOrdinal,
            part.SpineIndex,
            part.PartIndex,
            part.PartCount,
            part.TrackNumber,
            OpusExportPolicy.Identity(snapshot.OutputPolicy),
            [.. part.Chunks.Select(chunk => new RecoveryPartInput(chunk.ChunkId, chunk.Index, chunk.TextSha256))],
            new string('a', 64),
            new RecoveryPartFormat("ogg_opus", "opus", 48000, 1, 48000, 7),
            1.5))];
    }

    [Fact]
    public async Task A_cover_interrupted_during_export_is_in_the_book_folder_after_resume()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-cover-resume");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) =>
            {
                entered.TrySetResult();
                release.Task.Wait(Wait, CancellationToken.None);
                cancellation.ThrowIfCancellationRequested();
                return ScriptedOpusEncoder.WritePart(request, 0.25);
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            Scripted(),
            encoder: encoder,
            bookBuilder: builder => builder
                .WithMetadata("Cover Book", "urn:uuid:cover-finalize", author: "Cover Author")
                .AddCover("Images/cover.png", "image/png", "finalize-cover-bytes")
                .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
                .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml"));
        var allChunks = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.TotalChunks > 0
            && report.CompletedChunks == report.TotalChunks);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, allChunks);
        await Task.WhenAll(allChunks.Signalled, entered.Task).WaitAsync(Wait);
        ready.Workflow.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));

        var provider = new FailingProvider();
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot, provider, encoder: new ScriptedOpusEncoder());
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(0, provider.Calls);
        string outputCover = Path.Combine(ConversionTestSupport.BookFolder(ready), "cover.png");
        Assert.True(File.Exists(outputCover), "The resumed book folder holds no cover image.");
        Assert.Equal(
            System.Text.Encoding.UTF8.GetBytes("finalize-cover-bytes"),
            File.ReadAllBytes(outputCover));
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string[] NativeAudioHashes(ConversionWorkTree tree) =>
        Directory.GetFiles(tree.Native, "*.mp3")
            .Order(StringComparer.Ordinal)
            .Select(ConversionTestSupport.Sha256OfFile)
            .ToArray();

    /// <summary>A provider a fully committed resume must never reach.</summary>
    private sealed class FailingProvider : ITtsProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("A resume with every chunk committed must not read the catalog.");
        }

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("A resume with every chunk committed must not synthesize.");
        }
    }
}
