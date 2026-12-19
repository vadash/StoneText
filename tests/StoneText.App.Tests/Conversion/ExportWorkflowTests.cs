using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The conversion-workflow export seam over real work trees and scripted encoders: a chapter
/// exports only when every chunk it needs is committed and valid, export overlaps ongoing
/// synthesis of other chapters, part order follows the frozen snapshot rather than completion
/// order, FFmpeg work stays bounded, failures name the chapter/part and keep completed work, and
/// valid recorded parts are reused under the frozen output policy while partial files are
/// discarded and regenerated.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    [Fact]
    public async Task A_ready_chapter_exports_while_another_chapter_still_synthesizes()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-overlap");
        string? heldText = null;
        var firstPart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                firstPart.TrySetResult();
                return WriteMeasured(request);
            },
        };
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (heldText is not null && request.Text == heldText)
            {
                if (!firstPart.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None))
                    throw new InvalidOperationException("Chapter one never exported while chapter two was held.");
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, encoder: encoder);
        heldText = SpeechText.ForProvider(
            SynthesisChunkPlanner
                .Plan(ready.Workflow.ReadSnapshot().Import!.IncludedChapters, ready.Analysis, EdgeProvider.ChunkLimitCharacters)
                .Last(chunk => chunk.SpineIndex == 1)
                .Text);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(2, status.TotalParts);
        Assert.Equal(2, status.CompletedParts);
        Assert.Contains(encoder.Requests, request => request.Title == "000100");
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        Assert.Equal(1, provider.MaxInFlight);
    }

    [Fact]
    public async Task Part_order_follows_the_frozen_snapshot_not_completion_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-order");
        string? heldText = null;
        var secondChapterExported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                if (request.Title == "000200")
                    secondChapterExported.TrySetResult();
                return WriteMeasured(request);
            },
        };
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (heldText is not null && request.Text == heldText
                && !secondChapterExported.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None))
            {
                throw new InvalidOperationException("Chapter two never exported before chapter one finished.");
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 2, encoder: encoder);
        heldText = SpeechText.ForProvider(
            SynthesisChunkPlanner
                .Plan(ready.Workflow.ReadSnapshot().Import!.IncludedChapters, ready.Analysis, EdgeProvider.ChunkLimitCharacters)[1]
                .Text);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        // Chapter two completed first and exported first; the plan still names it 000200 and the
        // earlier chapter's output 000100 with the earlier track number.
        Assert.Equal("000200", encoder.Requests[0].Title);
        Assert.Equal("000100", encoder.Requests[1].Title);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        ExportedPart[] parts = ConversionTestSupport.ExportedParts(ready);
        Assert.Equal(["000100.opus", "000200.opus"], parts.Select(part => part.FileName).ToArray());
        Assert.Equal([1, 2], parts.Select(part => part.TrackNumber).ToArray());
    }

    [Fact]
    public async Task Export_work_stays_bounded_and_never_launches_more_than_the_configured_jobs()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-bounded");
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        var snapshot = SnapshotWithOnePartChapters("11111111-1111-1111-1111-111111111111", chapters: 4);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        Assert.Equal(4, plan.TotalParts);

        int inFlight = 0;
        int maxInFlight = 0;
        int started = 0;
        using var gate = new ManualResetEventSlim(false);
        using var starts = new SemaphoreSlim(0);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                int current = Interlocked.Increment(ref inFlight);
                Interlocked.Increment(ref started);
                int observed = Volatile.Read(ref maxInFlight);
                while (current > observed)
                {
                    int previous = Interlocked.CompareExchange(ref maxInFlight, current, observed);
                    if (previous == observed)
                        break;
                    observed = previous;
                }
                starts.Release();
                Assert.True(gate.Wait(TimeSpan.FromSeconds(20), CancellationToken.None), "The bounded export never released a job.");
                Interlocked.Decrement(ref inFlight);
                return ScriptedOpusEncoder.WritePart(request, 1.0);
            },
        };
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var export = new ConversionExportRun(
            snapshot, plan, ConversionWorkTree.Open(workRoot), booksParent, encoder, concurrency: 2, recovery, cancellation,
            validationParallelism: 2);
        Task run = export.RunAsync(new CommittedChunkFeed(
            CommittedChunks(snapshot, durationSeconds: 1.0),
            AsyncEnumerable.Empty<CommittedChunk>()));
        Assert.True(await starts.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.True(await starts.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(2, Volatile.Read(ref started));
        gate.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(4, Volatile.Read(ref started));
        Assert.Equal(2, maxInFlight);
        Assert.Equal(4, export.CompletedParts);
        Assert.Null(export.Failure);
        Assert.Equal(4, Directory.GetFiles(export.BookDirectory, "*.opus").Length);
        Assert.Equal(4, recovery.Parts.Count);
    }

    [Fact]
    public async Task An_export_failure_names_the_chapter_and_part_and_keeps_completed_work()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-failure");
        // Parts export concurrently and a failure stops new export work, so the failing part
        // waits for the sibling part to be committed. "Completed work stays" is then a fixed
        // precondition instead of a race between the failure and the sibling's first encode.
        var completedPart = new CollectingProgress(report => report.CompletedParts >= 1);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                if (request.Title != "000200")
                    return WriteMeasured(request);
                Assert.True(
                    completedPart.Signalled.Wait(TimeSpan.FromSeconds(20), CancellationToken.None),
                    "The sibling part never committed before the failing part ran.");
                throw new OpusEncodingException("The encoder could not finish this part.");
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, completedPart));

        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Equal(1, failure.ChapterSpineIndex);
        Assert.Equal("000200.opus", failure.PartFileName);
        Assert.Contains("000200.opus", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("could not finish", failure.Reason, StringComparison.Ordinal);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.Equal(ConversionStage.Export, status.Failure!.Stage);
        Assert.Equal("000200.opus", status.Failure.PartFileName);
        Assert.Equal(
            ["000100", "000200"],
            encoder.Requests.Select(request => request.Title).Order(StringComparer.Ordinal));

        Assert.Equal(["000100.opus"], ConversionTestSupport.PartFiles(ready));
        Assert.Single(ConversionTestSupport.RecordedParts(ready));
        Assert.Empty(Directory.GetFiles(BookDirectory(ready), "*.tmp"));
        string native = ready.Tree.Native;
        Assert.Equal(10, Directory.GetFiles(native, "*.mp3").Length);
        Assert.Equal(10, Directory.GetFiles(native, "*.json").Length);
    }

    [Fact]
    public async Task A_cancelled_encode_commits_no_part_and_records_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-cancel-part");
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        var snapshot = SnapshotWithOnePartChapters("22222222-2222-4222-8222-222222222222", chapters: 1);
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                entered.TrySetResult();
                Assert.True(release.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None), "The encode gate was never released.");
                return ScriptedOpusEncoder.WritePart(request, 1.0);
            },
        };
        var export = new ConversionExportRun(
            snapshot, plan, ConversionWorkTree.Open(workRoot), booksParent, encoder, concurrency: 1, recovery, cancellation,
            validationParallelism: 2);
        Task run = export.RunAsync(new CommittedChunkFeed(
            CommittedChunks(snapshot, durationSeconds: 1.0),
            AsyncEnumerable.Empty<CommittedChunk>()));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        cancellation.Cancel();
        release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(export.Failure);
        Assert.Equal(0, export.CompletedParts);
        Assert.Empty(recovery.Parts);
        Assert.Empty(Directory.GetFiles(export.BookDirectory, "*.opus"));
        Assert.Empty(Directory.GetFiles(export.BookDirectory, "*.tmp"));
    }

    [Fact]
    public async Task A_crash_mid_encode_leaves_no_part_and_the_next_export_regenerates_partial_files()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-crash");
        var failing = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                ScriptedOpusEncoder.WritePart(request, 0.25);
                throw new OpusEncodingException("The process died mid-encode.");
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: failing);
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Empty(ConversionTestSupport.PartFiles(ready));
        Assert.Empty(ConversionTestSupport.RecordedParts(ready));
        Assert.Empty(Directory.GetFiles(BookDirectory(ready), "*.tmp"));

        // A crash can leave the sibling temporary file and an unrecorded final part. Neither is
        // complete, so the next export discards both and regenerates the parts.
        string folder = BookDirectory(ready);
        File.WriteAllText(Path.Combine(folder, $"000100.opus.{Guid.NewGuid():N}.tmp"), "partial");
        File.WriteAllText(Path.Combine(folder, "000200.opus"), "unrecorded");
        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);

        await reopened.ResumeConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        Assert.Equal(2, encoder.Requests.Count);
        Assert.Equal(2, ConversionTestSupport.ExportedParts(ready).Length);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Resume_reuses_valid_recorded_parts_under_the_frozen_policy_and_regenerates_a_corrupt_one()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-reuse");
        // A blocked parent metadata copy stops the run at finalization, so every part is committed
        // and recorded while the work tree stays offered for a real resume.
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        Directory.CreateDirectory(Path.Combine(
            ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        string first = Path.Combine(BookDirectory(ready), "000100.opus");
        string second = Path.Combine(BookDirectory(ready), "000200.opus");
        string firstHash = ConversionTestSupport.Sha256OfFile(first);
        string secondHash = ConversionTestSupport.Sha256OfFile(second);

        // The recorded parts are reused as-is even though the live workflow now configures a
        // different output policy: reuse follows the frozen one.
        Directory.Delete(Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        var reuseEncoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot,
            Scripted(),
            outputPolicy: OutputPolicy.Create(64000, 3, 200, 600),
            encoder: reuseEncoder);
        await reopened.ResumeConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Empty(reuseEncoder.Requests);
        Assert.Equal(firstHash, ConversionTestSupport.Sha256OfFile(first));
        Assert.Equal(secondHash, ConversionTestSupport.Sha256OfFile(second));
        Assert.False(Directory.Exists(ready.Tree.Root));

        // A damaged recorded part in an unfinished conversion is discarded and re-encoded with the
        // snapshot's 48 kbps / 7, never with the live workflow's 64 kbps / 3.
        string secondCase = WorkPaths.NewCaseDirectory("export-reuse-repair");
        ReadyWorkflow interrupted = ReadyWorkflow.Create(secondCase, Scripted());
        Directory.CreateDirectory(Path.Combine(
            interrupted.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => interrupted.Workflow.StartConversionAsync(CancellationToken.None));
        string folder = BookDirectory(interrupted);
        string damaged = Path.Combine(folder, "000100.opus");
        File.WriteAllText(damaged, "not an opus part");
        string keptHash = ConversionTestSupport.Sha256OfFile(Path.Combine(folder, "000200.opus"));
        Directory.Delete(Path.Combine(interrupted.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        var repairEncoder = new ScriptedOpusEncoder();
        BookWorkflow repaired = ReadyWorkflow.Open(
            interrupted.DataRoot,
            Scripted(),
            outputPolicy: OutputPolicy.Create(64000, 3, 200, 600),
            encoder: repairEncoder);
        await repaired.ResumeConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, repaired.ReadSnapshot().Conversion.Phase);
        PartEncodingRequest request = Assert.Single(repairEncoder.Requests);
        Assert.Equal("000100", request.Title);
        Assert.Equal(48000, request.NominalBitrateBps);
        Assert.Equal(7, request.CompressionLevel);
        Assert.Equal(keptHash, ConversionTestSupport.Sha256OfFile(Path.Combine(folder, "000200.opus")));
        Assert.NotEqual("not an opus part", File.ReadAllText(damaged));
        Assert.Equal(2, ConversionTestSupport.ExportedParts(interrupted).Length);
        Assert.False(Directory.Exists(interrupted.Tree.Root));
    }

    [Fact]
    public async Task Resume_regenerates_a_part_whose_recorded_duration_is_past_the_tolerance()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-reuse-duration");
        // A blocked parent metadata copy stops the run at finalization, so every part is committed
        // and recorded while the work tree stays offered for a real resume.
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string blocker = Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json");
        Directory.CreateDirectory(blocker);
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        string partPath = Path.Combine(BookDirectory(ready), "000100.opus");
        string partHash = ConversionTestSupport.Sha256OfFile(partPath);

        // The part bytes stay intact; its record claims a duration past the conversion's one
        // tolerance from what the file measures, so the part cannot be reused.
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonNode recorded = recovery["parts"]!.AsArray()
            .Single(entry => entry!["file_name"]!.GetValue<string>() == "000100.opus")!;
        double recordedDuration = recorded["duration_seconds"]!.GetValue<double>();
        recorded["duration_seconds"] =
            recordedDuration + CommittedAudio.DurationToleranceSeconds + 0.01;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        Assert.Equal(partHash, ConversionTestSupport.Sha256OfFile(partPath));

        Directory.Delete(blocker);
        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        await reopened.ResumeConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal("000100", Assert.Single(encoder.Requests).Title);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        ExportedPart regenerated = ConversionTestSupport.ExportedParts(ready)
            .Single(part => part.FileName == "000100.opus");
        Assert.Equal(recordedDuration, regenerated.DurationSeconds, 9);
    }

    [Fact]
    public async Task An_invalid_frozen_output_policy_fails_visibly_and_is_never_re_encoded_with_defaults()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-policy");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        // A blocked parent copy stops the run at finalization, keeping the tree and its snapshot.
        Directory.CreateDirectory(Path.Combine(
            ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        Directory.Delete(Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}.json"));
        string snapshotPath = ready.Tree.Snapshot;
        string recoveryPath = ready.Tree.Recovery;
        File.WriteAllText(
            snapshotPath,
            File.ReadAllText(snapshotPath).Replace("\"nominal_bitrate_bps\": 48000", "\"nominal_bitrate_bps\": 100"));
        string snapshotSha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(snapshotPath)));
        JsonNode recovery = JsonNode.Parse(File.ReadAllText(recoveryPath))!;
        recovery["snapshot_sha256"] = snapshotSha;
        File.WriteAllText(recoveryPath, recovery.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Contains("nominal bitrate 100", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("not re-encoded", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(encoder.Requests);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
    }

    [Fact]
    public async Task A_book_with_no_included_speech_produces_no_parts_but_writes_both_metadata_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-empty");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, false);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(0, status.TotalParts);
        Assert.Equal(0, status.CompletedParts);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string audioCopy = Path.Combine(booksParent, folder, $"{folder}.json");
        string parentCopy = Path.Combine(booksParent, $"{folder}.json");
        Assert.True(File.Exists(audioCopy));
        Assert.True(File.Exists(parentCopy));
        Assert.Empty(ConversionTestSupport.ExportedParts(ready));
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task A_preexisting_final_folder_is_a_collision_that_is_never_overwritten()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-collision");
        string folder = Path.Combine(
            caseDirectory, "data", "books", $"ready--{ReadyWorkflow.ConversionId}");
        Directory.CreateDirectory(folder);
        string foreign = Path.Combine(folder, "unrelated.txt");
        File.WriteAllText(foreign, "keep me");

        var encoder = new ScriptedOpusEncoder();
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Contains("already contains a file", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(encoder.Requests);
        Assert.Equal("keep me", File.ReadAllText(foreign));
        Assert.Equal(["unrelated.txt"], Directory.GetFiles(folder).Select(path => Path.GetFileName(path)!).ToArray());
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static EncodedPart WriteMeasured(PartEncodingRequest request) =>
        ScriptedOpusEncoder.WritePart(
            request,
            request.SourceAudioPaths.Sum(path => ConversionTestSupport.MeasuredDurationOf(path))
                + ScriptedOpusEncoder.GapSecondsOf(request));

    private static string BookDirectory(ReadyWorkflow ready) =>
        Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}");

    private static ConversionSnapshot SnapshotWithOnePartChapters(string conversionId, int chapters) =>
        ChapterPartPlannerTests.Snapshot(
            Enumerable.Range(0, chapters).Select(ChapterPartPlannerTests.Chapter).ToArray(),
            Enumerable.Range(0, chapters).Select(index => ChapterPartPlannerTests.Chunk(index, index, 100)).ToArray());

    private static CommittedChunk[] CommittedChunks(ConversionSnapshot snapshot, double durationSeconds) =>
        snapshot.Chunks
            .Select(chunk => new CommittedChunk(
                chunk,
                $"native/{chunk.ChunkId}.mp3",
                $"sha-{chunk.Index}",
                durationSeconds))
            .ToArray();
}
