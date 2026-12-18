using System.Security.Cryptography;
using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The bounded synthesis run over a frozen checkpoint: index-ordered commits regardless of
/// completion order, the effective concurrency cap, typed per-chunk failures that keep earlier
/// commits, real cancellation that keeps committed work and never commits a late success, strict
/// rejection of empty/partial/wrong-format audio, and a mid-run profile change that stops
/// scheduling with a mismatch.
/// </summary>
public sealed class SynthesisRunTests
{
    [Fact]
    public async Task A_run_commits_ordered_audio_records_and_recovery_despite_out_of_order_completion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-ordered");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            if (Interlocked.Increment(ref arrivals) == 1)
                held.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var progress = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.TotalChunks > 1 && report.CompletedChunks == report.TotalChunks - 1);

        // The interrupted tree is only readable until cleanup; copy it aside at finalized.
        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        Task conversion = ready.Workflow.StartConversionAsync(
            CancellationToken.None, new TeeProgress(progress, retained.AtFinalized));
        // All but the held chunk commit while the first request is still in flight.
        await progress.Signalled;
        held.SetResult();
        await conversion;

        string retainedRoot = retained.CopyRoot;
        string native = ConversionWorkTree.Open(retainedRoot).Native;
        string[] audioFiles = Directory.GetFiles(native, "*.mp3");
        Assert.Equal(8, audioFiles.Length);
        Assert.Equal(8, Directory.GetFiles(native, "*.json").Length);
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));

        using JsonDocument recovery = ReadJson(ConversionWorkTree.Open(retainedRoot).Recovery);
        JsonElement root = recovery.RootElement;
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.Equal("finalize", root.GetProperty("phase").GetString());
        Assert.Equal(
            Sha256OfFile(ConversionWorkTree.Open(retainedRoot).Snapshot),
            root.GetProperty("snapshot_sha256").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("failure").ValueKind);
        JsonElement[] chunks = root.GetProperty("chunks").EnumerateArray().ToArray();
        Assert.Equal(
            Enumerable.Range(0, 8).Select(index => $"chunk-{index:D6}").ToArray(),
            chunks.Select(chunk => chunk.GetProperty("chunk_id").GetString()!).ToArray());

        JsonElement first = chunks[0];
        string audioPath = Path.Combine(native, "chunk-000000.mp3");
        Assert.Equal(0, first.GetProperty("chunk_index").GetInt32());
        Assert.Matches("^[0-9a-f]{64}$", first.GetProperty("input_fingerprint").GetString()!);
        Assert.Equal("edge", first.GetProperty("provider").GetString());
        Assert.Equal(ReadyBook.NarratorVoice, first.GetProperty("voice_id").GetString());
        Assert.Equal("mp3/24000hz/mono/96000bps", first.GetProperty("profile").GetString());
        Assert.Equal("native/chunk-000000.mp3", first.GetProperty("relative_native_path").GetString());
        Assert.Equal(Sha256OfFile(audioPath), first.GetProperty("content_sha256").GetString());
        Assert.Equal(2 * 576 / 24000.0, first.GetProperty("duration_seconds").GetDouble(), 6);
        JsonElement format = first.GetProperty("format");
        Assert.Equal("mp3", format.GetProperty("container").GetString());
        Assert.Equal(24000, format.GetProperty("sample_rate_hz").GetInt32());
        Assert.Equal(1, format.GetProperty("channels").GetInt32());
        Assert.Equal(96000, format.GetProperty("target_bitrate_bps").GetInt32());

        using JsonDocument record = ReadJson(Path.Combine(native, "chunk-000000.json"));
        Assert.Equal(1, record.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal(ReadyWorkflow.ConversionId, record.RootElement.GetProperty("conversion_id").GetString());
        Assert.Equal(
            first.GetProperty("input_fingerprint").GetString(),
            record.RootElement.GetProperty("chunk").GetProperty("input_fingerprint").GetString());

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(8, ready.Workflow.ReadSnapshot().Conversion.CompletedChunks);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Requested_five_with_provider_capacity_two_runs_exactly_two_requests_in_flight()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-bounded");
        var bothInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            if (Interlocked.Increment(ref inFlight) >= 2)
                bothInFlight.TrySetResult();
            bothInFlight.Task.Wait(CancellationToken.None);
            Interlocked.Decrement(ref inFlight);
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(2));
            return ScriptedProvider.Result(request, 2);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 5);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        // Two groups participate: the online group every speaking role synthesizes through and
        // the CPU group the two fallback rows hold. The online group runs at its provider's
        // capacity of two, and the fallback group owns no chunk to synthesize.
        Assert.Equal(ScriptedProviderDescriptions.Edge.UsableConcurrency, status.Widths.Online);
        Assert.Equal(ScriptedProviderDescriptions.Wav.UsableConcurrency, status.Widths.Cpu);
        Assert.Equal(0, status.Widths.Gpu);
        Assert.Equal(
            ScriptedProviderDescriptions.Edge.UsableConcurrency + ScriptedProviderDescriptions.Wav.UsableConcurrency,
            status.Widths.Total);

        Assert.Equal(ScriptedProviderDescriptions.Edge.UsableConcurrency, provider.MaxInFlight);
        Assert.Equal(8, provider.Requests.Count);
    }

    [Fact]
    public async Task A_failure_names_its_chunk_and_keeps_earlier_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-failure");
        int calls = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            if (Interlocked.Increment(ref calls) == 3)
            {
                throw new TtsFailedException(
                    "The service rejected the voice silently.", TtsFailureKind.WorkerReported, TtsFailureCategory.VoiceUnusable);
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.False(failure.IsMismatch);
        Assert.Equal(2, failure.ChunkIndex);
        Assert.Equal("chunk-000002", failure.ChunkId);
        Assert.Equal("narrator", failure.Role);
        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Contains("rejected the voice", failure.Reason, StringComparison.Ordinal);

        string native = ready.Tree.Native;
        Assert.True(File.Exists(Path.Combine(native, "chunk-000000.mp3")));
        Assert.True(File.Exists(Path.Combine(native, "chunk-000001.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000002.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000002.json")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000007.mp3")));
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));

        using JsonDocument recovery = ReadJson(ready.Tree.Recovery);
        JsonElement recordedFailure = recovery.RootElement.GetProperty("failure");
        Assert.Equal("synthesis", recordedFailure.GetProperty("stage").GetString());
        Assert.Equal("chunk-000002", recordedFailure.GetProperty("chunk_id").GetString());
        Assert.Equal(2, recordedFailure.GetProperty("chunk_index").GetInt32());
        Assert.Equal("narrator", recordedFailure.GetProperty("role").GetString());
        JsonElement[] committed = recovery.RootElement.GetProperty("chunks").EnumerateArray().ToArray();
        Assert.Equal(["chunk-000000", "chunk-000001"],
            committed.Select(chunk => chunk.GetProperty("chunk_id").GetString()!).ToArray());

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.True(ready.Workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal("chunk-000002", status.Failure!.ChunkId);
        Assert.Equal(2, status.CompletedChunks);
    }

    [Fact]
    public async Task Cancellation_keeps_committed_chunks_and_never_commits_a_late_success()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-cancelled");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedRequestSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool lateRequestObservedCancellation = false;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (request.Text == SpeechText.ForProvider(ReadyBook.ChapterOneDialogue))
            {
                blockedRequestSeen.TrySetResult();
                release.Task.Wait(CancellationToken.None);
                lateRequestObservedCancellation = cancellation.IsCancellationRequested;
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var progress = new CollectingProgress(report => report.Stage == "synthesizing" && report.CompletedChunks >= 1);

        Task conversion = ready.Workflow.StartConversionAsync(CancellationToken.None, progress);
        await Task.WhenAll(progress.Signalled, blockedRequestSeen.Task);
        ready.Workflow.CancelConversion();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => conversion);

        Assert.True(lateRequestObservedCancellation);
        Assert.True(ready.Workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ReadSnapshot().Conversion.Phase);
        string native = ready.Tree.Native;
        // The blocked request's chunk never commits: no audio and no record for it, and the
        // interrupted request leaves no temporary sibling behind.
        Assert.False(File.Exists(Path.Combine(native, "chunk-000001.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000001.json")));
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));

        using JsonDocument recovery = ReadJson(ready.Tree.Recovery);
        Assert.Equal(JsonValueKind.Null, recovery.RootElement.GetProperty("failure").ValueKind);
        // Which chunks committed before the cancel landed is the run's own business — commits
        // that happened before the cancellation are kept whatever order the workers reached
        // them. The recovery record must therefore agree with the durable inventory it claims:
        // exactly the chunks whose audio exists on disk, at least one of them, none of them the
        // blocked chunk, and every one of them backed by a parseable record naming itself.
        string[] onDisk = Directory.GetFiles(native, "*.mp3")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        string[] recorded = recovery.RootElement.GetProperty("chunks").EnumerateArray()
            .Select(chunk => chunk.GetProperty("chunk_id").GetString()!)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(onDisk);
        Assert.DoesNotContain("chunk-000001", onDisk);
        Assert.Equal(onDisk, recorded);
        foreach (string chunkId in recorded)
        {
            using JsonDocument record = ReadJson(Path.Combine(native, chunkId + ".json"));
            Assert.Equal(chunkId, record.RootElement.GetProperty("chunk").GetProperty("chunk_id").GetString());
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("partial")]
    [InlineData("stereo")]
    public async Task Empty_partial_or_wrong_format_audio_is_a_typed_synthesis_failure(string kind)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"conversion-bad-audio-{kind}");
        byte[] audio = kind switch
        {
            "empty" => [],
            "partial" => ConversionTestSupport.PartialFrames(2),
            _ => ConversionTestSupport.StereoFrames(2),
        };
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(audio, declaredFrames: 2), ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal(0, failure.ChunkIndex);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.False(string.IsNullOrEmpty(failure.Reason));
        string native = ready.Tree.Native;
        Assert.Empty(Directory.GetFiles(native, "*.mp3"));
        Assert.Empty(Directory.GetFiles(native, "*.json"));
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public async Task A_pre_existing_native_file_makes_the_commit_a_failure()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-untracked-native");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2), ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        string planted = ready.Tree.NativeAudio("chunk-000000", "mp3");
        File.WriteAllBytes(planted, ConversionTestSupport.NativeFrames(1));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal(0, failure.ChunkIndex);
        Assert.Contains("never overwrites", failure.Reason, StringComparison.Ordinal);
        // The planted file is untouched and no record was written for the failed chunk.
        Assert.Equal(ConversionTestSupport.NativeFrames(1), File.ReadAllBytes(planted));
        Assert.False(File.Exists(ready.Tree.NativeRecord("chunk-000000")));
        Assert.Empty(Directory.GetFiles(ready.Tree.Native, "*.tmp"));
    }

    [Fact]
    public async Task A_declared_duration_that_contradicts_the_measured_audio_is_a_failure()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-duration-mismatch");
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(2));
            // Two frames measure 0.048 s; the reply claims half a second.
            return ScriptedProvider.Result(request, 25);
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Contains("measures", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("declared", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native, "*.mp3"));
    }

    [Fact]
    public async Task Cancellation_before_the_start_writes_no_checkpoint_and_no_audio()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-cancelled-before-start");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ready.Workflow.StartConversionAsync(cancellation.Token));

        // Cancellation before the checkpoint is not a failure and leaves no stage: nothing durable
        // was started, the book is not locked, and no request was made.
        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Null(ready.Workflow.ReadSnapshot().Conversion.Failure);
        Assert.False(ready.Workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Empty(provider.Requests);
        Assert.False(File.Exists(ready.Tree.Snapshot));
        Assert.False(File.Exists(ready.Tree.Recovery));
        Assert.Empty(Directory.GetFiles(ready.Tree.Native));
    }

    [Fact]
    public async Task A_changed_synthesis_identity_stops_the_run_with_a_mismatch()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-mismatch");
        SynthesisIdentity? current = null;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            TtsSynthesisResult result = ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
            current = current! with
            {
                Providers =
                [
                    .. current.Providers.Select(section => section with { PackageRevision = "changed-catalog" }),
                ],
            };
            return result;
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, identitySource: _ => current!);
        current = SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal) { [EdgeProvider.ProviderId] = "fixture-catalog-1" },
            new TtsProviderRegistry(provider),
            [EdgeProvider.ProviderId]);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.True(failure.IsMismatch);
        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Contains("package_revision", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("fixture-catalog-1", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("changed-catalog", failure.Reason, StringComparison.Ordinal);
        Assert.Equal(1, failure.ChunkIndex);
        Assert.Single(provider.Requests);
        string native = ready.Tree.Native;
        Assert.True(File.Exists(Path.Combine(native, "chunk-000000.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000001.mp3")));
        using JsonDocument recovery = ReadJson(ready.Tree.Recovery);
        JsonElement recorded = recovery.RootElement.GetProperty("failure");
        Assert.Equal("synthesis", recorded.GetProperty("stage").GetString());
        Assert.Contains("package_revision", recorded.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_start_is_refused_while_in_flight_and_after_it_settled()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-single-flight");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRequestSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            if (Interlocked.Increment(ref arrivals) == 1)
            {
                firstRequestSeen.TrySetResult();
                held.Task.Wait(CancellationToken.None);
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        int settled = 0;
        ready.Workflow.ConversionSettled += () => Interlocked.Increment(ref settled);

        Task conversion = ready.Workflow.StartConversionAsync(CancellationToken.None);
        await firstRequestSeen.Task;
        Assert.True(ready.Workflow.ReadSnapshot().ConversionInFlight);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        held.SetResult();
        await conversion;

        Assert.Equal(1, Volatile.Read(ref settled));
        Assert.False(ready.Workflow.ReadSnapshot().ConversionInFlight);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        Assert.Equal(1, Volatile.Read(ref settled));
    }

    [Fact]
    public async Task A_failed_run_cancels_the_other_request_which_never_commits_its_late_success()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-failure-settle");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failureRaised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool tokenSignalledAtReturn = false;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (request.Text == SpeechText.ForProvider(ReadyBook.ChapterOneDialogue))
            {
                blockedSeen.TrySetResult();
                using CancelRegistrationAuto registration = new(cancellationObserved, cancellation);
                release.Task.Wait(CancellationToken.None);
                tokenSignalledAtReturn = cancellation.IsCancellationRequested;
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                    request, settings, CancellationToken.None);
            }
            if (request.Text == ReadyBook.ChapterTwoUnknown)
            {
                failureRaised.TrySetResult();
                throw new TtsFailedException(
                    "canned synthesis failure", TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        int settled = 0;
        ready.Workflow.ConversionSettled += () => Interlocked.Increment(ref settled);

        Task conversion = ready.Workflow.StartConversionAsync(CancellationToken.None);
        await Task.WhenAll(blockedSeen.Task, failureRaised.Task);
        // The first failure signals the running request through its real token before it returns.
        await cancellationObserved.Task;
        release.SetResult();

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(() => conversion);

        Assert.Equal("chunk-000006", failure.ChunkId);
        Assert.True(tokenSignalledAtReturn);
        Assert.Equal(1, Volatile.Read(ref settled));
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        string native = ready.Tree.Native;
        Assert.True(File.Exists(Path.Combine(native, "chunk-000000.mp3")));
        Assert.False(File.Exists(Path.Combine(native, "chunk-000001.mp3")));
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));
    }

    [Fact]
    public async Task Conversion_drain_subscription_fires_once_and_misses_after_settlement()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-drain");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            cancellation.ThrowIfCancellationRequested();
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        int drained = 0;

        Assert.False(ready.Workflow.TryBeginConversionDrain(() => drained++));
        Task conversion = ready.Workflow.StartConversionAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(ready.Workflow.TryBeginConversionDrain(() => drained++));
        Assert.Equal(0, drained);
        release.SetResult();
        await conversion;

        Assert.Equal(1, drained);
        Assert.False(ready.Workflow.TryBeginConversionDrain(() => drained++));
        Assert.False(ready.Workflow.ReadSnapshot().ConversionInFlight);
    }

    [Fact]
    public async Task A_recovery_refresh_failure_never_masks_the_conversion_failure_or_wedges_settlement()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-refresh-failure");
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (_, _, _) =>
            throw new TtsFailedException(
                "canned synthesis failure", TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        string workParent = Directory.GetParent(ready.Tree.Root)!.FullName;
        string malformedId = "ffffffff-ffff-ffff-ffff-ffffffffffff";
        string malformedRoot = Path.Combine(workParent, malformedId);
        Directory.CreateDirectory(malformedRoot);
        File.WriteAllText(
            Path.Combine(malformedRoot, "snapshot.json"),
            $$"""{"schema_version":8,"conversion_id":"{{malformedId}}","chunks":null}""");
        int settled = 0;
        ready.Workflow.ConversionSettled += () => Interlocked.Increment(ref settled);

        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(1, Volatile.Read(ref settled));
        Assert.False(ready.Workflow.ReadSnapshot().ConversionInFlight);
    }

    [Fact]
    public async Task An_identity_source_that_throws_mid_run_stops_siblings_and_records_the_failure()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-identity-throw");
        int armed = 0;
        int thrown = 0;
        int calls = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                Volatile.Write(ref armed, 1);
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                    request, settings, cancellation);
            }
            if (call == 2 && cancellation.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250)))
                cancellation.ThrowIfCancellationRequested();
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, cancellation);
        }, ScriptedProviderDescriptions.EdgeWithConcurrency(2));
        SynthesisIdentity identity = SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal) { [EdgeProvider.ProviderId] = "fixture-catalog-1" },
            new TtsProviderRegistry(provider),
            [EdgeProvider.ProviderId]);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 2,
            identitySource: _ =>
            {
                if (Volatile.Read(ref armed) != 0 && Interlocked.Exchange(ref thrown, 1) == 0)
                {
                    throw new ConversionFailedException(
                        ConversionStage.Synthesis,
                        "The identity refresh failed mid-run.");
                }
                return identity;
            });

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("The identity refresh failed mid-run.", failure.Reason);
        Assert.InRange(calls, 1, 2);
        using JsonDocument recovery = ReadJson(ready.Tree.Recovery);
        JsonElement recordedFailure = recovery.RootElement.GetProperty("failure");
        Assert.Equal("synthesis", recordedFailure.GetProperty("stage").GetString());
        Assert.Equal("The identity refresh failed mid-run.", recordedFailure.GetProperty("reason").GetString());
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    private static JsonDocument ReadJson(string path) => JsonDocument.Parse(File.ReadAllBytes(path));

    private static string Sha256OfFile(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}

/// <summary>Registers a callback on a request token and completes the given signal when it fires.</summary>
internal sealed class CancelRegistrationAuto : IDisposable
{
    private readonly CancellationTokenRegistration _registration;

    public CancelRegistrationAuto(TaskCompletionSource signal, CancellationToken token) =>
        _registration = token.Register(() => signal.TrySetResult());

    public void Dispose() => _registration.Dispose();
}
