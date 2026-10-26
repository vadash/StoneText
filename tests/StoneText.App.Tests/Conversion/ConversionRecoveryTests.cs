using System.Text.Json.Nodes;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The interrupted-conversion recovery seam over real files: launch offers exactly the valid
/// unfinished pair and never auto-resumes, resume reuses only audio that still matches the frozen
/// identity and repairs everything else, the saved cast and naming survive without the EPUB or an
/// analysis run, changed scheduling is honored while audio identity is not, cancellation keeps
/// committed chunks, and discard deletes exactly its own work tree.
/// </summary>
public sealed class ConversionRecoveryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task An_interrupted_conversion_is_offered_without_auto_resume_and_blocks_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-offer");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        byte[] snapshotBefore = File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json"));
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);

        ConversionRecoveryOffer? offer = reopened.UnfinishedConversion;
        Assert.NotNull(offer);
        Assert.Equal(ReadyWorkflow.ConversionId, offer.ConversionId);
        Assert.Equal("ready.epub", offer.BookFileName);
        Assert.Equal(ready.Workflow.CurrentImport!.BookStem, offer.BookStem);
        Assert.Equal(2, offer.CommittedChunks);
        Assert.Equal(8, offer.TotalChunks);
        Assert.True(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.CurrentImport);
        Assert.Null(reopened.CurrentAnalysis);
        Assert.Empty(provider.Requests);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json")));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => reopened.Import(ready.EpubPath));
        Assert.Contains("resume", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discard", refused.Message, StringComparison.OrdinalIgnoreCase);

        BookWorkflow restarted = ReadyWorkflow.Open(dataRoot, provider);
        Assert.Equal(offer, restarted.UnfinishedConversion);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(Path.Combine(ready.WorkRoot, "snapshot.json")));
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task An_invalid_pair_or_an_orphan_folder_is_ignored_kept_and_does_not_block_import()
    {
        string referenceCase = WorkPaths.NewCaseDirectory("recovery-invalid-reference");
        ReadyWorkflow reference = await ReadyWorkflow.InterruptAfterCommitsAsync(referenceCase, commits: 2);

        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-invalid");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string workParent = Path.Combine(dataRoot, "work");
        Directory.CreateDirectory(workParent);

        string orphan = Path.Combine(workParent, "orphan");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "snapshot.json"), "{}");
        File.WriteAllText(Path.Combine(orphan, "recovery.json"), "not json");

        string disagreement = Path.Combine(workParent, "33333333-3333-3333-3333-333333333333");
        CopyDirectory(reference.WorkRoot, disagreement);
        string disagreementSnapshotPath = Path.Combine(disagreement, "snapshot.json");
        JsonNode snapshot = ConversionTestSupport.ReadNode(disagreementSnapshotPath);
        snapshot["conversion_id"] = "33333333-3333-3333-3333-333333333333";
        ConversionTestSupport.WriteJson(disagreementSnapshotPath, snapshot);
        string disagreementRecoveryPath = Path.Combine(disagreement, "recovery.json");
        JsonNode recovery = ConversionTestSupport.ReadNode(disagreementRecoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(disagreementSnapshotPath));
        ConversionTestSupport.WriteJson(disagreementRecoveryPath, recovery);

        BookWorkflow reopened = ReadyWorkflow.Open(
            dataRoot,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.UnfinishedConversion);
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.True(File.Exists(Path.Combine(orphan, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "recovery.json")));

        ImportResult imported = reopened.Import(reference.EpubPath);
        Assert.NotNull(imported);
        Assert.True(File.Exists(Path.Combine(orphan, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(disagreement, "snapshot.json")));
    }

    [Fact]
    public async Task A_work_tree_without_a_pair_is_not_offered_and_does_not_block_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-precheckpoint");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        string workRoot = ready.WorkRoot;
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));

        Assert.Null(reopened.UnfinishedConversion);
        Assert.False(reopened.HasUnfinishedConversion);
        ImportResult imported = reopened.Import(ready.EpubPath);
        Assert.NotNull(imported);
        Assert.True(Directory.Exists(workRoot));
    }

    [Fact]
    public async Task A_pair_whose_snapshot_hash_or_conversion_ids_disagree_is_not_offered()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-disagreement");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string recoveryPath = Path.Combine(ready.WorkRoot, "recovery.json");
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = new string('0', 64);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongHash = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(wrongHash.UnfinishedConversion);
        Assert.False(wrongHash.HasUnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["conversion_id"] = "99999999-9999-9999-9999-999999999999";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongId = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(wrongId.UnfinishedConversion);
        Assert.False(wrongId.HasUnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.NotNull(restored.UnfinishedConversion);
    }

    [Fact]
    public async Task A_finalization_record_that_contradicts_its_copies_is_not_offered()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-finalization-contradiction");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, IdleProvider());
        // The run completes and removes its tree; the finalized pair and the snapshot are
        // captured at the report and rewritten into a recreated work folder, so the only thing
        // under test is the record's own consistency.
        using WorkTreeCapture capture = await FinalizedConversion.RetainAsync(ready);
        string dataRoot = ready.DataRoot;
        string recoveryPath = Path.Combine(ready.WorkRoot, "recovery.json");
        byte[] goodRecovery = File.ReadAllBytes(recoveryPath);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        Assert.True(File.Exists(Path.Combine(ready.WorkRoot, "snapshot.json")));

        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["finalize_complete"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow contradicted = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(contradicted.UnfinishedConversion);
        Assert.True(File.Exists(recoveryPath));

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["audio_metadata_path"] = $"books/elsewhere/{folder}.json";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow wrongPath = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(wrongPath.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["content_sha256"] = "";
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow noHash = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(noHash.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["finalization"]!["cleanup_pending"] = false;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);
        BookWorkflow cleanupDone = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.Null(cleanupDone.UnfinishedConversion);

        File.WriteAllBytes(recoveryPath, goodRecovery);
        BookWorkflow restored = ReadyWorkflow.Open(dataRoot, IdleProvider());
        Assert.NotNull(restored.UnfinishedConversion);
    }

    [Fact]
    public async Task Resume_reuses_only_intact_audio_and_repairs_missing_corrupt_extra_and_unrecorded_files()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-repair");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 6);
        string native = Path.Combine(ready.WorkRoot, "native");
        string chunk0 = Path.Combine(native, "chunk-000000.mp3");
        byte[] chunk0Bytes = File.ReadAllBytes(chunk0);
        DateTime chunk0Written = File.GetLastWriteTimeUtc(chunk0);
        string dataRoot = ready.DataRoot;

        File.Delete(Path.Combine(native, "chunk-000001.mp3"));
        File.WriteAllBytes(Path.Combine(native, "chunk-000002.mp3"), ConversionTestSupport.PartialFrames(1));
        File.WriteAllBytes(Path.Combine(native, "chunk-000003.mp3"), []);

        string recoveryPath = Path.Combine(ready.WorkRoot, "recovery.json");
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray chunks = recovery["chunks"]!.AsArray();
        chunks[4]!["input_fingerprint"] = new string('0', 64);
        chunks[5]!["content_sha256"] = new string('1', 64);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        File.WriteAllBytes(Path.Combine(native, "chunk-999999.mp3"), ConversionTestSupport.NativeFrames(1));
        File.WriteAllText(Path.Combine(native, "chunk-000006.json"), "{}");
        File.WriteAllText(Path.Combine(native, "chunk-000000.mp3.orphan.tmp"), "tmp");
        File.WriteAllText(Path.Combine(ready.WorkRoot, "tmp", "leftover.tmp"), "tmp");

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);
        // The resume repairs the tree, finalizes, and cleans up; the tree is copied aside at the
        // report so the repaired native area and the final record stay assertable.
        using var completed = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ConversionStatus.Phase);
        Assert.Equal(8, reopened.ConversionStatus.CompletedChunks);
        Assert.Equal(7, provider.Requests.Count);
        string completedNative = Path.Combine(completed.CopyRoot, "native");
        Assert.Equal(chunk0Bytes, File.ReadAllBytes(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(chunk0Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(8, Directory.GetFiles(completedNative, "*.mp3").Length);
        Assert.Equal(8, Directory.GetFiles(completedNative, "*.json").Length);
        Assert.Empty(Directory.GetFiles(completed.CopyRoot, "*.tmp", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(ready.WorkRoot));
        // The repaired book's final parts are the ones the surviving metadata records.
        Assert.Equal(2, ConversionTestSupport.ExportedParts(ready).Length);

        JsonNode final = ConversionTestSupport.ReadNode(Path.Combine(completed.CopyRoot, "recovery.json"));
        string[] ids = final["chunks"]!.AsArray()
            .Select(chunk => chunk!["chunk_id"]!.GetValue<string>())
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 8).Select(index => $"chunk-{index:D6}").ToArray(), ids);
        Assert.Null(final["failure"]);
        Assert.Equal(
            ConversionTestSupport.Sha256Of(File.ReadAllBytes(Path.Combine(completed.CopyRoot, "snapshot.json"))),
            final["snapshot_sha256"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_resumed_run_commits_in_index_order_despite_out_of_order_completion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-resume-ordered");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            if (Interlocked.Increment(ref arrivals) == 1)
                held.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        var progress = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.TotalChunks > 1
            && report.CompletedChunks == report.TotalChunks - 1);

        using var completed = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(caseDirectory, "completed-work"));
        Task resume = reopened.ResumeConversionAsync(
            CancellationToken.None,
            new TeeProgress(progress, completed.AtFinalized));
        await progress.Signalled.WaitAsync(Wait);
        held.SetResult();
        await resume.WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ConversionStatus.Phase);
        Assert.Equal(8, reopened.ConversionStatus.CompletedChunks);
        JsonNode recovery = ConversionTestSupport.ReadNode(Path.Combine(completed.CopyRoot, "recovery.json"));
        string[] ids = recovery["chunks"]!.AsArray()
            .Select(chunk => chunk!["chunk_id"]!.GetValue<string>())
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 8).Select(index => $"chunk-{index:D6}").ToArray(), ids);
        Assert.False(Directory.Exists(ready.WorkRoot));
    }

    [Fact]
    public async Task Resume_needs_neither_the_epub_nor_analysis_and_restores_the_frozen_cast_and_naming()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-self-contained");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        ImportResult before = ready.Workflow.CurrentImport!;
        string workRoot = ready.WorkRoot;
        string snapshotPath = Path.Combine(workRoot, "snapshot.json");
        byte[] snapshotBefore = File.ReadAllBytes(snapshotPath);
        string[] chapterHrefs = before.Chapters.Select(chapter => chapter.SourceHref).ToArray();
        string?[] chapterTitles = before.Chapters.Select(chapter => chapter.Title).ToArray();
        bool[] chapterIncluded = before.Chapters.Select(chapter => chapter.Included).ToArray();
        string[] roles = ready.Workflow.CastRoles.Select(role => role.DisplayName).ToArray();
        string[] voices = ready.Workflow.CastRoles
            .Select(role => ready.Workflow.Assignment(role)!.Voice.VoiceId)
            .ToArray();
        VoiceProvenance[] provenances = ready.Workflow.CastRoles
            .Select(role => ready.Workflow.Assignment(role)!.Provenance)
            .ToArray();
        AccentSelection accents = ready.Workflow.CastingAccents;

        File.Delete(ready.EpubPath);
        Directory.Delete(Path.Combine(workRoot, "analysis"), recursive: true);

        bool analyzed = false;
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, analyzeRan: () => analyzed = true);

        // The restored book reads only while the resume holds it: completing clears the in-session
        // state, so the frozen cast and naming are captured at the first synthesis report.
        ImportResult? restoredImport = null;
        string[]? restoredRoles = null;
        string[]? restoredVoices = null;
        VoiceProvenance[]? restoredProvenances = null;
        AccentSelection? restoredAccents = null;
        bool readinessComplete = false;
        bool analysisAbsentAtRestore = false;
        var capture = new InlineProgress(report =>
        {
            if (report.Stage != "synthesizing" || restoredImport is not null)
                return;
            restoredImport = reopened.CurrentImport;
            restoredRoles = reopened.CastRoles.Select(role => role.DisplayName).ToArray();
            restoredVoices = reopened.CastRoles
                .Select(role => reopened.Assignment(role)!.Voice.VoiceId).ToArray();
            restoredProvenances = reopened.CastRoles
                .Select(role => reopened.Assignment(role)!.Provenance).ToArray();
            restoredAccents = reopened.CastingAccents;
            readinessComplete = reopened.Readiness.Complete;
            analysisAbsentAtRestore = reopened.CurrentAnalysis is null;
        });
        using var snapshotKeep = new WorkTreeCapture(workRoot, Path.Combine(caseDirectory, "snapshot-copy"));
        await reopened.ResumeConversionAsync(
            CancellationToken.None, new TeeProgress(capture, snapshotKeep.AtFinalized)).WaitAsync(Wait);

        Assert.False(analyzed);
        Assert.Equal(6, provider.Requests.Count);
        Assert.True(analysisAbsentAtRestore);
        Assert.Equal(ConversionPhase.Completed, reopened.ConversionStatus.Phase);
        Assert.False(reopened.IsConversionStarted);
        Assert.Null(reopened.CurrentImport);
        Assert.False(Directory.Exists(workRoot));

        Assert.NotNull(restoredImport);
        Assert.Equal(before.ConversionId, restoredImport!.ConversionId);
        Assert.Equal(workRoot, restoredImport.WorkRoot);
        Assert.Equal(before.BookStem, restoredImport.BookStem);
        Assert.Equal(before.OriginalFileName, restoredImport.OriginalFileName);
        Assert.Equal(chapterHrefs, restoredImport.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Assert.Equal(chapterTitles, restoredImport.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Equal(chapterIncluded, restoredImport.Chapters.Select(chapter => chapter.Included).ToArray());
        Assert.All(restoredImport.Chapters, chapter => Assert.Equal("", chapter.Text));
        Assert.Equal(roles, restoredRoles!);
        Assert.Equal(voices, restoredVoices!);
        Assert.Equal(provenances, restoredProvenances!);
        Assert.Equal(accents, restoredAccents!);
        Assert.True(readinessComplete);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(Path.Combine(snapshotKeep.CopyRoot, "snapshot.json")));
    }

    [Fact]
    public async Task Resume_honors_changed_requested_concurrency_bounded_by_provider_capacity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-scheduling");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2, requestedConcurrency: 1);
        string native = Path.Combine(ready.WorkRoot, "native");
        string chunk0 = Path.Combine(native, "chunk-000000.mp3");
        DateTime chunk0Written = File.GetLastWriteTimeUtc(chunk0);
        DateTime chunk1Written = File.GetLastWriteTimeUtc(Path.Combine(native, "chunk-000001.mp3"));

        var bothInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            if (Interlocked.Increment(ref inFlight) >= 2)
                bothInFlight.TrySetResult();
            bothInFlight.Task.Wait(CancellationToken.None);
            Interlocked.Decrement(ref inFlight);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 5);
        using var completed = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        ConversionStatus status = reopened.ConversionStatus;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(5, status.RequestedConcurrency);
        Assert.Equal(2, status.EffectiveConcurrency);
        Assert.True(status.ConcurrencyCapped);
        Assert.Equal(2, provider.MaxInFlight);
        Assert.Equal(6, provider.Requests.Count);
        string completedNative = Path.Combine(completed.CopyRoot, "native");
        Assert.Equal(
            chunk0Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(
            chunk1Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000001.mp3")));
        Assert.Equal(8, Directory.GetFiles(completedNative, "*.mp3").Length);
        Assert.False(Directory.Exists(ready.WorkRoot));
    }

    [Theory]
    [InlineData("package")]
    [InlineData("profile")]
    [InlineData("runtime")]
    [InlineData("provider")]
    [InlineData("chunk-limit")]
    public async Task A_resumed_run_stops_on_a_changed_audio_identity_and_keeps_committed_chunks(string field)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"recovery-identity-{field}");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        JsonNode snapshot = ConversionTestSupport.ReadNode(Path.Combine(ready.WorkRoot, "snapshot.json"));
        JsonNode synthesis = snapshot["synthesis"]!;
        string package = synthesis["package_revision"]!.GetValue<string>();
        string profile = synthesis["profile"]!.GetValue<string>();
        string runtime = synthesis["runtime_revision"]!.GetValue<string>();
        int chunkLimit = synthesis["chunk_limit_characters"]!.GetValue<int>();

        EdgeCatalogResult catalog = ReadyWorkflow.Catalog();
        Func<SynthesisIdentity>? identitySource = null;
        if (field == "package")
        {
            catalog = new EdgeCatalogResult(catalog.Records, "changed-catalog", catalog.RetrievedAt);
        }
        else
        {
            identitySource = () => new SynthesisIdentity(
                field == "provider" ? "other-provider" : "edge",
                field == "chunk-limit" ? chunkLimit + 1 : chunkLimit,
                field == "profile" ? "mp3/changed-profile" : profile,
                package,
                field == "runtime" ? "sha256:changed-runtime" : runtime,
                2);
        }

        var provider = new ScriptedProvider(
            catalog, ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot, provider, requestedConcurrency: 5, identitySource: identitySource);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.True(failure.IsMismatch);
        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Contains(field switch
        {
            "package" => "package_revision",
            "profile" => "output_profile",
            "runtime" => "runtime_revision",
            "provider" => "provider_id",
            _ => "chunk_limit_characters",
        }, failure.Reason, StringComparison.Ordinal);
        Assert.Contains(field switch
        {
            "package" => "changed-catalog",
            "profile" => "mp3/changed-profile",
            "runtime" => "sha256:changed-runtime",
            "provider" => "other-provider",
            _ => (chunkLimit + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, failure.Reason, StringComparison.Ordinal);
        Assert.Contains("restore", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(provider.Requests);
        string native = Path.Combine(ready.WorkRoot, "native");
        Assert.Equal(2, Directory.GetFiles(native, "*.mp3").Length);
        JsonNode recovery = ConversionTestSupport.ReadNode(Path.Combine(ready.WorkRoot, "recovery.json"));
        Assert.Equal(2, recovery["chunks"]!.AsArray().Count);
        Assert.Equal(ConversionPhase.Failed, reopened.ConversionStatus.Phase);
        Assert.True(reopened.IsConversionStarted);
        Assert.NotNull(reopened.UnfinishedConversion);
    }

    [Fact]
    public async Task A_missing_assigned_voice_fails_visibly_without_requests_and_keeps_the_assignment()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-missing-voice");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Equal("narrator", failure.Role);
        Assert.Contains("Narrator", failure.Reason, StringComparison.Ordinal);
        Assert.Contains(ReadyBook.NarratorVoice, failure.Reason, StringComparison.Ordinal);
        Assert.Empty(provider.Requests);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(ready.WorkRoot, "native"), "*.mp3").Length);
        CastRole narrator = reopened.CastRoles[0];
        Assert.Equal(ReadyBook.NarratorVoice, reopened.Assignment(narrator)!.Voice.VoiceId);
        CastRoleProblem problem = Assert.Single(reopened.Readiness.Problems, candidate => candidate.Role.RoleKey == narrator.RoleKey);
        Assert.Equal(CastProblemKind.VoiceUnavailable, problem.Kind);
        Assert.Contains(ReadyBook.NarratorVoice, problem.Reason, StringComparison.Ordinal);
        Assert.Equal(ConversionPhase.Failed, reopened.ConversionStatus.Phase);
    }

    [Fact]
    public async Task A_catalog_failure_on_resume_fails_visibly_without_requests()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-catalog-failure");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var provider = new FailingCatalogProvider();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Contains("catalog", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(provider.Requests);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(ready.WorkRoot, "native"), "*.mp3").Length);
        Assert.Equal(ConversionPhase.Failed, reopened.ConversionStatus.Phase);
    }

    [Fact]
    public async Task Cancelling_a_resumed_run_keeps_committed_chunks_and_the_next_resume_redoes_only_missing_work()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-resume-cancel");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            blocked.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            cancellation.ThrowIfCancellationRequested();
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 1);
        var progress = new CollectingProgress(report => report.Stage == "synthesizing" && report.CompletedChunks >= 3);

        Task resume = reopened.ResumeConversionAsync(CancellationToken.None, progress);
        await Task.WhenAll(progress.Signalled, blocked.Task).WaitAsync(Wait);
        reopened.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume.WaitAsync(Wait));

        string native = Path.Combine(ready.WorkRoot, "native");
        Assert.Equal(ConversionPhase.Cancelled, reopened.ConversionStatus.Phase);
        Assert.Equal(3, Directory.GetFiles(native, "*.mp3").Length);
        Assert.True(File.Exists(Path.Combine(native, "chunk-000002.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000003.mp3")));
        JsonNode recovery = ConversionTestSupport.ReadNode(Path.Combine(ready.WorkRoot, "recovery.json"));
        Assert.Equal(3, recovery["chunks"]!.AsArray().Count);
        Assert.NotNull(reopened.UnfinishedConversion);

        var nextProvider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow next = ReadyWorkflow.Open(ready.DataRoot, nextProvider);
        using var completed = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(caseDirectory, "completed-work"));
        await next.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(5, nextProvider.Requests.Count);
        Assert.Equal(8, Directory.GetFiles(Path.Combine(completed.CopyRoot, "native"), "*.mp3").Length);
        Assert.Equal(ConversionPhase.Completed, next.ConversionStatus.Phase);
        Assert.False(Directory.Exists(ready.WorkRoot));
    }

    [Fact]
    public async Task A_moved_data_root_resumes_to_completion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-moved-root");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string moved = Path.Combine(caseDirectory, "moved-data");
        Directory.Move(ready.DataRoot, moved);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(moved, provider);

        Assert.Equal(ReadyWorkflow.ConversionId, reopened.UnfinishedConversion!.ConversionId);
        string movedWorkRoot = Path.Combine(moved, "work", ReadyWorkflow.ConversionId);
        using var completed = new WorkTreeCapture(
            movedWorkRoot, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ConversionStatus.Phase);
        Assert.Equal(8, reopened.ConversionStatus.CompletedChunks);
        Assert.Equal(8, Directory.GetFiles(Path.Combine(completed.CopyRoot, "native"), "*.mp3").Length);
        Assert.StartsWith(moved, completed.Source, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(movedWorkRoot));
    }

    [Fact]
    public async Task Discard_deletes_only_this_conversions_work_tree_and_protected_paths_survive()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string dataRoot = ready.DataRoot;
        string workParent = Path.Combine(dataRoot, "work");
        string customVoice = Path.Combine(dataRoot, "voices", "custom", "pack.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(customVoice)!);
        File.WriteAllText(customVoice, "voice");
        string otherWork = Path.Combine(workParent, "44444444-4444-4444-4444-444444444444");
        Directory.CreateDirectory(otherWork);
        File.WriteAllText(Path.Combine(otherWork, "notes.txt"), "other book");
        string unrelated = Path.Combine(workParent, "unrelated.txt");
        File.WriteAllText(unrelated, "keep");
        string output = Path.Combine(dataRoot, "output", "ready--x", "audio.opus");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, "audio");
        string metadata = Path.Combine(dataRoot, "output", "ready--x.json");
        File.WriteAllText(metadata, "{}");

        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, IdleProvider());
        reopened.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(ready.WorkRoot));
        Assert.True(File.Exists(ready.EpubPath));
        Assert.True(File.Exists(customVoice));
        Assert.True(File.Exists(Path.Combine(otherWork, "notes.txt")));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(output));
        Assert.True(File.Exists(metadata));
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.UnfinishedConversion);

        ImportResult imported = reopened.Import(ready.EpubPath);
        Assert.NotNull(imported);
        Assert.Equal(ConversionPhase.Idle, reopened.ConversionStatus.Phase);
    }

    [Fact]
    public async Task Discard_is_refused_while_a_resumed_run_is_in_flight()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-inflight");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 1);

        Task resume = reopened.ResumeConversionAsync(CancellationToken.None);
        await entered.Task.WaitAsync(Wait);
        Assert.Throws<InvalidOperationException>(() => reopened.DiscardUnfinishedConversion());
        reopened.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume.WaitAsync(Wait));

        Assert.NotNull(reopened.UnfinishedConversion);
        Assert.True(Directory.Exists(ready.WorkRoot));
    }

    [Fact]
    public async Task Multiple_unfinished_conversions_offer_the_newest_then_the_next_after_discard()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-multiple");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string workParent = Path.Combine(ready.DataRoot, "work");
        string secondId = "55555555-5555-5555-5555-555555555555";
        string secondRoot = Path.Combine(workParent, secondId);
        CopyDirectory(ready.WorkRoot, secondRoot);
        string secondSnapshot = Path.Combine(secondRoot, "snapshot.json");
        JsonNode snapshot = ConversionTestSupport.ReadNode(secondSnapshot);
        snapshot["conversion_id"] = secondId;
        ConversionTestSupport.WriteJson(secondSnapshot, snapshot);
        string secondRecovery = Path.Combine(secondRoot, "recovery.json");
        JsonNode recovery = ConversionTestSupport.ReadNode(secondRecovery);
        recovery["conversion_id"] = secondId;
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(secondSnapshot));
        ConversionTestSupport.WriteJson(secondRecovery, recovery);

        DateTime older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(ready.WorkRoot, "recovery.json"), older);
        File.SetLastWriteTimeUtc(secondRecovery, older.AddMinutes(5));

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, IdleProvider());
        Assert.Equal(secondId, reopened.UnfinishedConversion!.ConversionId);

        reopened.DiscardUnfinishedConversion();
        Assert.Equal(ReadyWorkflow.ConversionId, reopened.UnfinishedConversion!.ConversionId);
        Assert.True(reopened.HasUnfinishedConversion);
        Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.Null(reopened.UnfinishedConversion);
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }

    [Fact]
    public async Task A_locked_file_makes_discard_fail_visibly_and_the_retry_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-discard-locked");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, IdleProvider());
        string lockedPath = Path.Combine(ready.WorkRoot, "native", "chunk-000000.mp3");

        using (FileStream locked = new(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ConversionCleanupException failure = Assert.Throws<ConversionCleanupException>(
                () => reopened.DiscardUnfinishedConversion());
            Assert.Contains("remains", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocks", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(reopened.HasUnfinishedConversion);
            Assert.NotNull(reopened.UnfinishedConversion);
            Assert.Throws<InvalidOperationException>(() => reopened.Import(ready.EpubPath));
        }

        reopened.DiscardUnfinishedConversion();
        Assert.False(reopened.HasUnfinishedConversion);
        Assert.False(Directory.Exists(ready.WorkRoot));
        Assert.NotNull(reopened.Import(ready.EpubPath));
    }

    private static ScriptedProvider IdleProvider() => new(
        ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
