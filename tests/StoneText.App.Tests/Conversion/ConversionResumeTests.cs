using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Resuming an unfinished conversion: intact audio is reused and everything else repaired, chunks
/// commit in index order, the saved cast and naming survive without the EPUB or an analysis run,
/// changed scheduling is honored while audio identity is not, and cancellation keeps committed
/// chunks.
/// </summary>
public sealed partial class ConversionResumeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Resume_reuses_only_intact_audio_and_repairs_missing_corrupt_extra_and_unrecorded_files()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-repair");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 6);
        string native = ready.Tree.Native;
        string chunk0 = Path.Combine(native, "chunk-000000.mp3");
        byte[] chunk0Bytes = File.ReadAllBytes(chunk0);
        DateTime chunk0Written = File.GetLastWriteTimeUtc(chunk0);
        string dataRoot = ready.DataRoot;

        File.Delete(Path.Combine(native, "chunk-000001.mp3"));
        File.WriteAllBytes(Path.Combine(native, "chunk-000002.mp3"), ConversionTestSupport.PartialFrames(1));
        File.WriteAllBytes(Path.Combine(native, "chunk-000003.mp3"), []);

        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray chunks = recovery["chunks"]!.AsArray();
        chunks[4]!["input_fingerprint"] = new string('0', 64);
        chunks[5]!["content_sha256"] = new string('1', 64);
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        File.WriteAllBytes(Path.Combine(native, "chunk-999999.mp3"), ConversionTestSupport.NativeFrames(1));
        File.WriteAllText(Path.Combine(native, "chunk-000006.json"), "{}");
        File.WriteAllText(Path.Combine(native, "chunk-000000.mp3.orphan.tmp"), "tmp");
        File.WriteAllText(ready.Tree.At("tmp", "leftover.tmp"), "tmp");

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(dataRoot, provider);
        // The resume repairs the tree, finalizes, and cleans up; the tree is copied aside at the
        // report so the repaired native area and the final record stay assertable.
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, reopened.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(9, provider.Requests.Count);
        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        Assert.Equal(chunk0Bytes, File.ReadAllBytes(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(chunk0Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000000.mp3")));
        Assert.Equal(10, Directory.GetFiles(completedNative, "*.mp3").Length);
        Assert.Equal(10, Directory.GetFiles(completedNative, "*.json").Length);
        Assert.Empty(Directory.GetFiles(completed.CopyRoot, "*.tmp", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(ready.Tree.Root));
        // The repaired book's final parts are the ones the surviving metadata records.
        Assert.Equal(2, ConversionTestSupport.ExportedParts(ready).Length);

        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        string[] ids = final["chunks"]!.AsArray()
            .Select(chunk => chunk!["chunk_id"]!.GetValue<string>())
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 10).Select(index => $"chunk-{index:D6}").ToArray(), ids);
        Assert.Null(final["failure"]);
        Assert.Equal(
            ConversionTestSupport.Sha256Of(File.ReadAllBytes(ConversionWorkTree.Open(completed.CopyRoot).Snapshot)),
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
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        Task resume = reopened.ResumeConversionAsync(
            CancellationToken.None,
            new TeeProgress(progress, completed.AtFinalized));
        await progress.Signalled.WaitAsync(Wait);
        held.SetResult();
        await resume.WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, reopened.ReadSnapshot().Conversion.CompletedChunks);
        JsonNode recovery = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        string[] ids = recovery["chunks"]!.AsArray()
            .Select(chunk => chunk!["chunk_id"]!.GetValue<string>())
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 10).Select(index => $"chunk-{index:D6}").ToArray(), ids);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Resume_needs_neither_the_epub_nor_analysis_and_restores_the_frozen_cast_and_naming()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-self-contained");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        ImportResult before = ready.Workflow.ReadSnapshot().Import!;
        string workRoot = ready.Tree.Root;
        string snapshotPath = ConversionWorkTree.Open(workRoot).Snapshot;
        byte[] snapshotBefore = File.ReadAllBytes(snapshotPath);
        int[] chapterSpineIndexes = before.Chapters.Select(chapter => chapter.SpineIndex).ToArray();
        string?[] chapterTitles = before.Chapters.Select(chapter => chapter.Title).ToArray();
        bool[] chapterIncluded = before.Chapters.Select(chapter => chapter.Included).ToArray();
        string[] roles = ready.Workflow.ReadSnapshot().Cast.Roles.Select(role => role.DisplayName).ToArray();
        string[] voices = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => ready.Workflow.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId)
            .ToArray();
        VoiceProvenance[] provenances = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => ready.Workflow.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Provenance)
            .ToArray();
        AccentSelection accents = ready.Workflow.ReadSnapshot().Cast.Accents;

        File.Delete(ready.EpubPath);
        Directory.Delete(ConversionWorkTree.Open(workRoot).AnalysisDirectory, recursive: true);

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
            restoredImport = reopened.ReadSnapshot().Import;
            restoredRoles = reopened.ReadSnapshot().Cast.Roles.Select(role => role.DisplayName).ToArray();
            restoredVoices = reopened.ReadSnapshot().Cast.Roles
                .Select(role => reopened.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId).ToArray();
            restoredProvenances = reopened.ReadSnapshot().Cast.Roles
                .Select(role => reopened.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Provenance).ToArray();
            restoredAccents = reopened.ReadSnapshot().Cast.Accents;
            readinessComplete = reopened.ReadSnapshot().Cast.Readiness.Complete;
            analysisAbsentAtRestore = reopened.ReadSnapshot().Analysis is null;
        });
        using var snapshotKeep = new WorkTreeCapture(workRoot, Path.Combine(caseDirectory, "snapshot-copy"));
        await reopened.ResumeConversionAsync(
            CancellationToken.None, new TeeProgress(capture, snapshotKeep.AtFinalized)).WaitAsync(Wait);

        Assert.False(analyzed);
        Assert.Equal(8, provider.Requests.Count);
        Assert.True(analysisAbsentAtRestore);
        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.False(reopened.ReadSnapshot().ConversionCheckpointed);
        Assert.Null(reopened.ReadSnapshot().Import);
        Assert.False(Directory.Exists(workRoot));

        Assert.NotNull(restoredImport);
        Assert.Equal(before.ConversionId, restoredImport!.ConversionId);
        Assert.Equal(workRoot, restoredImport.Tree.Root);
        Assert.Equal(before.BookStem, restoredImport.BookStem);
        Assert.Equal(before.OriginalFileName, restoredImport.OriginalFileName);
        Assert.Equal(chapterSpineIndexes, restoredImport.Chapters.Select(chapter => chapter.SpineIndex).ToArray());
        Assert.Equal(chapterTitles, restoredImport.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Equal(chapterIncluded, restoredImport.Chapters.Select(chapter => chapter.Included).ToArray());
        Assert.All(restoredImport.Chapters, chapter => Assert.Equal("", chapter.Text));
        Assert.Equal(roles, restoredRoles!);
        Assert.Equal(voices, restoredVoices!);
        Assert.Equal(provenances, restoredProvenances!);
        Assert.Equal(accents, restoredAccents!);
        Assert.True(readinessComplete);
        Assert.Equal(snapshotBefore, File.ReadAllBytes(ConversionWorkTree.Open(snapshotKeep.CopyRoot).Snapshot));
    }

    [Fact]
    public async Task Resume_honors_changed_requested_concurrency_bounded_by_provider_capacity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-scheduling");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2, requestedConcurrency: 1);
        string native = ready.Tree.Native;
        string[] committed = Directory.GetFiles(native, "*.mp3");
        Assert.Equal(2, committed.Length);
        Dictionary<string, DateTime> committedWritten = committed.ToDictionary(
            path => Path.GetFileName(path), File.GetLastWriteTimeUtc);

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
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        ConversionStatus status = reopened.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        // The cast holds a fallback voice from the offline provider, so its group joins the run:
        // the online group keeps the Edge width and the CPU group holds the offline width.
        Assert.Equal(ScriptedProviderDescriptions.Edge.UsableConcurrency, status.Widths.Online);
        Assert.Equal(ScriptedProviderDescriptions.Wav.UsableConcurrency, status.Widths.Cpu);
        Assert.Equal(0, status.Widths.Gpu);
        Assert.Equal(
            ScriptedProviderDescriptions.Edge.UsableConcurrency + ScriptedProviderDescriptions.Wav.UsableConcurrency,
            status.Widths.Total);
        // Every chunk belongs to the online batch, which still runs exactly at its own capacity.
        Assert.Equal(ScriptedProviderDescriptions.Edge.UsableConcurrency, provider.MaxInFlight);
        // The resume synthesizes only the chunks the interrupt left missing.
        Assert.Equal(status.TotalChunks - committed.Length, provider.Requests.Count);
        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        foreach ((string fileName, DateTime writtenAt) in committedWritten)
            Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(Path.Combine(completedNative, fileName)));
        Assert.Equal(status.TotalChunks, Directory.GetFiles(completedNative, "*.mp3").Length);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Theory]
    [InlineData("package")]
    [InlineData("profile")]
    [InlineData("runtime")]
    [InlineData("device")]
    [InlineData("provider")]
    [InlineData("chunk-limit")]
    public async Task A_resumed_run_stops_on_a_changed_audio_identity_and_keeps_committed_chunks(string field)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"recovery-identity-{field}");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot);
        JsonNode[] sections = [.. snapshot["synthesis"]!["providers"]!.AsArray().Select(node => node!)];
        JsonNode edge = sections.Single(
            section => section["provider_id"]!.GetValue<string>() == ScriptedProviderDescriptions.Edge.ProviderId);
        int chunkLimit = edge["chunk_limit_characters"]!.GetValue<int>();

        TtsCatalogResult catalog = ReadyWorkflow.Catalog();
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null;
        if (field == "package")
        {
            catalog = new TtsCatalogResult(catalog.Records, "changed-catalog", catalog.RetrievedAt);
        }
        else
        {
            // The frozen identity carries one section per participating provider, so the injected
            // one must too: a single-section identity would report the provider set as the
            // difference first and never reach the field this case changes.
            identitySource = _ => new SynthesisIdentity([.. sections.Select(Mutated)]);
        }

        // Every section the checkpoint froze, with the one field this case changes applied to the
        // Edge section the case names.
        SynthesisProviderIdentity Mutated(JsonNode section)
        {
            string providerId = section["provider_id"]!.GetValue<string>();
            bool changed = providerId == ScriptedProviderDescriptions.Edge.ProviderId;
            bool deviceChanged = field == "device"
                && providerId == ScriptedProviderDescriptions.WavProviderId;
            string? device = deviceChanged ? "cuda" : section["device"]?.GetValue<string>();
            return new SynthesisProviderIdentity(
                changed && field == "provider" ? "other-provider" : providerId,
                changed && field == "chunk-limit"
                    ? chunkLimit + 1
                    : section["chunk_limit_characters"]!.GetValue<int>(),
                changed && field == "profile"
                    ? new TtsAudioFormat("mp3", 24000, 1, targetBitrateBps: 128000)
                    : JsonSerializer.Deserialize<TtsAudioFormat>(
                        section["native_format"]!.ToJsonString(), ConversionJson.Options)!,
                device,
                section["package_revision"]!.GetValue<string>(),
                changed && field == "runtime"
                    ? "sha256:changed-runtime"
                    : section["runtime_revision"]!.GetValue<string>(),
                changed
                    ? ScriptedProviderDescriptions.Edge.UsableConcurrency
                    : ScriptedProviderDescriptions.Wav.UsableConcurrency,
                SynthesisGroups.OfDevice(device));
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
            "device" => "device",
            "provider" => "provider_id",
            _ => "chunk_limit_characters",
        }, failure.Reason, StringComparison.Ordinal);
        Assert.Contains(field switch
        {
            "package" => "changed-catalog",
            "profile" => "mp3/24000hz/mono/128000bps",
            "runtime" => "sha256:changed-runtime",
            "device" => "cuda",
            "provider" => "other-provider",
            _ => (chunkLimit + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, failure.Reason, StringComparison.Ordinal);
        if (field == "device")
            Assert.Contains("'cpu'", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("restore", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(provider.Requests);
        string native = ready.Tree.Native;
        Assert.Equal(2, Directory.GetFiles(native, "*.mp3").Length);
        JsonNode recovery = ConversionTestSupport.ReadNode(ready.Tree.Recovery);
        Assert.Equal(2, recovery["chunks"]!.AsArray().Count);
        Assert.Equal(ConversionPhase.Failed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.True(reopened.ReadSnapshot().ConversionCheckpointed);
        Assert.NotNull(reopened.ReadSnapshot().Unfinished);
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
        Assert.Equal(2, Directory.GetFiles(ready.Tree.Native, "*.mp3").Length);
        CastRole narrator = reopened.ReadSnapshot().Cast.Roles[0];
        Assert.Equal(ReadyBook.NarratorVoice, reopened.ReadSnapshot().Cast.StateOf(narrator)?.Assignment!.Voice.VoiceId);
        CastRoleProblem problem = Assert.Single(reopened.ReadSnapshot().Cast.Readiness.Problems, candidate => candidate.Role.RoleKey == narrator.RoleKey);
        Assert.Equal(CastProblemKind.VoiceUnavailable, problem.Kind);
        Assert.Contains(ReadyBook.NarratorVoice, problem.Reason, StringComparison.Ordinal);
        Assert.Equal(ConversionPhase.Failed, reopened.ReadSnapshot().Conversion.Phase);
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
        Assert.Equal(2, Directory.GetFiles(ready.Tree.Native, "*.mp3").Length);
        Assert.Equal(ConversionPhase.Failed, reopened.ReadSnapshot().Conversion.Phase);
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
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 1);
        var progress = new CollectingProgress(report => report.Stage == "synthesizing" && report.CompletedChunks >= 3);

        Task resume = reopened.ResumeConversionAsync(CancellationToken.None, progress);
        await Task.WhenAll(progress.Signalled, blocked.Task).WaitAsync(Wait);
        reopened.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume.WaitAsync(Wait));

        string native = ready.Tree.Native;
        Assert.Equal(ConversionPhase.Cancelled, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(3, Directory.GetFiles(native, "*.mp3").Length);
        Assert.True(File.Exists(Path.Combine(native, "chunk-000002.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000003.mp3")));
        JsonNode recovery = ConversionTestSupport.ReadNode(ready.Tree.Recovery);
        Assert.Equal(3, recovery["chunks"]!.AsArray().Count);
        Assert.NotNull(reopened.ReadSnapshot().Unfinished);

        var nextProvider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow next = ReadyWorkflow.Open(ready.DataRoot, nextProvider);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await next.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(7, nextProvider.Requests.Count);
        Assert.Equal(10, Directory.GetFiles(ConversionWorkTree.Open(completed.CopyRoot).Native, "*.mp3").Length);
        Assert.Equal(ConversionPhase.Completed, next.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(ready.Tree.Root));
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

        Assert.Equal(ReadyWorkflow.ConversionId, reopened.ReadSnapshot().Unfinished!.ConversionId);
        string movedWorkRoot = Path.Combine(moved, "work", ReadyWorkflow.ConversionId);
        using var completed = new WorkTreeCapture(
            movedWorkRoot, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, reopened.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(10, Directory.GetFiles(ConversionWorkTree.Open(completed.CopyRoot).Native, "*.mp3").Length);
        Assert.StartsWith(moved, completed.Source, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(movedWorkRoot));
    }

}
