using System.Text.Json;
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
/// A book whose cast spans several speech providers. Each provider's chunks drain as one batch,
/// ordered by that provider's lowest chunk index and run at that provider's own width. The
/// online, CPU, and GPU groups advance at the same time, while inside a group one provider runs
/// at a time and releases its workers before the next batch starts while the last provider stays warm.
/// </summary>
public sealed class SynthesisGroupTests
{
    private static TimeSpan Wait => TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Online_and_gpu_groups_synthesize_at_the_same_time()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-online-gpu");
        var onlineArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gpuArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string onlineId = "online-fixture";
        const string gpuId = "gpu-fixture";
        var online = new ScriptedProvider(
            Catalog(onlineId, gpuId),
            Gated(Mp3, onlineArrived, gpuArrived.Task),
            ScriptedProviderDescriptions.Online(onlineId),
            released: null);
        var gpu = new ScriptedProvider(
            Catalog(onlineId, gpuId),
            Gated(Wav, gpuArrived, onlineArrived.Task),
            ScriptedProviderDescriptions.Cuda(gpuId));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, online, requestedConcurrency: 4, extraProviders: [gpu], assignVoices: false);
        Assign(
            ready.Workflow,
            (CastRoleKind.Narrator, onlineId),
            (CastRoleKind.Character, gpuId),
            (CastRoleKind.UnknownSpeaker, gpuId),
            (CastRoleKind.FallbackFemale, ScriptedProviderDescriptions.WavProviderId),
            (CastRoleKind.FallbackMale, ScriptedProviderDescriptions.WavProviderId));

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        // Each gate holds its request until the other group's first request arrives, so reaching
        // the end proves the online and GPU groups advanced together.
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public async Task Two_gpu_providers_run_one_at_a_time_and_release_between_batches()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-gpu-serial");
        const string firstId = "gpu-first";
        const string secondId = "gpu-second";
        var log = new List<string>();
        int concurrent = 0;
        int maxConcurrent = 0;
        void Note(string entry)
        {
            lock (log)
                log.Add(entry);
        }

        TtsSynthesisResult Body(
            string providerId,
            TtsSynthesisRequest request,
            TtsSynthesisSettings settings,
            CancellationToken cancellation)
        {
            Note("request:" + providerId);
            lock (log)
                maxConcurrent = Math.Max(maxConcurrent, ++concurrent);
            try
            {
                return Wav(request, settings, cancellation);
            }
            finally
            {
                lock (log)
                    concurrent--;
            }
        }

        var first = new ScriptedProvider(
            Catalog(firstId, secondId),
            (request, settings, cancellation) => Body(firstId, request, settings, cancellation),
            ScriptedProviderDescriptions.Cuda(firstId),
            () => Note("release:" + firstId));
        var second = new ScriptedProvider(
            Catalog(firstId, secondId),
            (request, settings, cancellation) => Body(secondId, request, settings, cancellation),
            ScriptedProviderDescriptions.Cuda(secondId),
            () => Note("release:" + secondId));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, first, requestedConcurrency: 4, extraProviders: [second], assignVoices: false);
        Assign(
            ready.Workflow,
            (CastRoleKind.Narrator, firstId),
            (CastRoleKind.Character, firstId),
            (CastRoleKind.UnknownSpeaker, secondId),
            (CastRoleKind.FallbackFemale, ScriptedProviderDescriptions.WavProviderId),
            (CastRoleKind.FallbackMale, ScriptedProviderDescriptions.WavProviderId));
        string[] expected = ExpectedBlocks(ready);
        Assert.Equal(2, expected.Length);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(expected, Blocks(log));
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(1, first.ReleaseCount);
        Assert.Equal(0, second.ReleaseCount);
        int lastFirstRequest = log.LastIndexOf("request:" + expected[0]);
        int firstRelease = log.IndexOf("release:" + expected[0]);
        int secondStart = log.IndexOf("request:" + expected[1]);
        Assert.True(firstRelease > lastFirstRequest, "The first provider was released before its batch ended.");
        Assert.True(
            firstRelease < secondStart,
            "The second provider started before the first provider's workers were released.");
    }

    [Fact]
    public async Task Two_cpu_providers_form_one_batch_each_in_chunk_order_at_their_width()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-cpu-batches");
        const string wideId = "cpu-wide";
        const string narrowId = "cpu-narrow";
        object gate = new();
        var log = new List<string>();
        var twoArrived = new CountdownEvent(2);
        int wideCalls = 0;
        var wide = new ScriptedProvider(
            Catalog(wideId, narrowId),
            (request, settings, cancellation) =>
            {
                lock (gate)
                    log.Add("request:" + wideId);
                int calls = Interlocked.Increment(ref wideCalls);
                if (calls <= 2)
                    twoArrived.Signal();
                if (!twoArrived.Wait(Wait, CancellationToken.None))
                    throw new TimeoutException("The wide provider never had two requests in flight.");
                return Wav(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.Local(wideId, usableConcurrency: 2));
        var narrow = new ScriptedProvider(
            Catalog(wideId, narrowId),
            (request, settings, cancellation) =>
            {
                lock (gate)
                    log.Add("request:" + narrowId);
                return Wav(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.Local(narrowId));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, wide, requestedConcurrency: 4, extraProviders: [narrow], assignVoices: false);
        Assign(
            ready.Workflow,
            (CastRoleKind.Narrator, wideId),
            (CastRoleKind.Character, wideId),
            (CastRoleKind.UnknownSpeaker, narrowId),
            (CastRoleKind.FallbackFemale, ScriptedProviderDescriptions.WavProviderId),
            (CastRoleKind.FallbackMale, ScriptedProviderDescriptions.WavProviderId));
        string[] expected = ExpectedBlocks(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(expected, Blocks(log));
        Assert.Equal(2, wide.MaxInFlight);
        Assert.Equal(1, narrow.MaxInFlight);
    }

    [Fact]
    public async Task An_online_role_that_falls_back_still_synthesizes_in_the_online_group()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-online-fallback");
        var fallbackArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var edge = new ScriptedProvider(
            CombinedCatalog(),
            (_, _, _) => throw new TtsFailedException(
                "The online service is unreachable.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var phonon = new ScriptedProvider(
            CombinedCatalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId is ScriptedProviderDescriptions.FemaleFallbackVoice
                    or ScriptedProviderDescriptions.MaleFallbackVoice)
                {
                    fallbackArrived.TrySetResult();
                    return Wav(request, settings, cancellation);
                }
                // The fallback provider's own batch is held here until the online group's fallback
                // request arrives, proving the fallback did not queue behind that batch.
                if (!fallbackArrived.Task.Wait(Wait, CancellationToken.None))
                    throw new TimeoutException("The fallback request never ran while the provider's batch was blocked.");
                return Wav(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, edge, requestedConcurrency: 1, extraProviders: [phonon], assignVoices: false);
        Assign(
            ready.Workflow,
            (CastRoleKind.Narrator, EdgeProvider.ProviderId),
            (CastRoleKind.Character, EdgeProvider.ProviderId),
            (CastRoleKind.UnknownSpeaker, ScriptedProviderDescriptions.WavProviderId),
            (CastRoleKind.FallbackFemale, ScriptedProviderDescriptions.WavProviderId),
            (CastRoleKind.FallbackMale, ScriptedProviderDescriptions.WavProviderId));
        using var captured = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await ready.Workflow.StartConversionAsync(CancellationToken.None, captured.AtFinalized).WaitAsync(Wait);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.True(status.FallbackChunks > 0, "The online role's chunks were never voiced by the fallback.");
        Assert.True(captured.Captured, "The run never reported finalized, so its records were not captured.");
        ConversionWorkTree tree = ConversionWorkTree.Open(captured.CopyRoot);
        using JsonDocument recovery = JsonDocument.Parse(File.ReadAllBytes(tree.Recovery));
        RecoveryChunk[] chunks = recovery.RootElement
            .GetProperty("chunks")
            .Deserialize<RecoveryChunk[]>(ConversionJson.Options)!;
        Assert.Contains(
            chunks,
            chunk => chunk.Provider == ScriptedProviderDescriptions.WavProviderId
                && chunk.VoiceId == ScriptedProviderDescriptions.FemaleFallbackVoice);
    }

    [Fact]
    public async Task Status_carries_the_per_group_widths_and_the_parallel_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-status");
        (ReadyWorkflow ready, _, _) = MixedBook(caseDirectory, edgeWidth: 2, phononWidth: 1);
        ConversionStatus? live = null;
        var progress = new InlineProgress(report =>
            live ??= report.Stage == "synthesizing" ? ready.Workflow.ReadSnapshot().Conversion : null);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, progress).WaitAsync(Wait);

        ConversionStatus status = live ?? throw new InvalidOperationException("No synthesizing stage.");
        Assert.Equal(2, status.Widths.Online);
        Assert.Equal(1, status.Widths.Cpu);
        Assert.Equal(0, status.Widths.Gpu);
        Assert.Equal(3, status.Widths.Total);
        Assert.Contains(
            "up to 3 requests in parallel (online 2, CPU 1, GPU 0)",
            status.StageText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_committed_chunk_records_the_provider_of_its_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-providers");
        (ReadyWorkflow ready, _, _) = MixedBook(caseDirectory);
        IReadOnlyList<SynthesisChunk> plan = Plan(ready);
        Dictionary<string, string> providerByRole = ProviderByRole(ready);
        using var capture = new WorkTreeCapture(ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.AtFinalized).WaitAsync(Wait);

        Assert.True(capture.Captured, "The run never reported finalized, so its work tree was not captured.");
        ConversionWorkTree captured = ConversionWorkTree.Open(capture.CopyRoot);
        using JsonDocument recovery = JsonDocument.Parse(File.ReadAllBytes(captured.Recovery));
        RecoveryChunk[] chunks = recovery.RootElement
            .GetProperty("chunks")
            .Deserialize<RecoveryChunk[]>(ConversionJson.Options)!;

        Assert.Equal(plan.Count, chunks.Length);
        foreach (RecoveryChunk chunk in chunks)
        {
            SynthesisChunk planned = plan[chunk.ChunkIndex];
            string provider = providerByRole[planned.Role];
            Assert.Equal(planned.ChunkId, chunk.ChunkId);
            Assert.Equal(provider, chunk.Provider);
            Assert.Equal(
                provider == ScriptedProviderDescriptions.WavProviderId ? ".wav" : ".mp3",
                Path.GetExtension(chunk.RelativeNativePath));
            string? nativePath = captured.RecordedNativeAudio(chunk.RelativeNativePath);
            Assert.NotNull(nativePath);
            Assert.True(File.Exists(nativePath), nativePath);
        }

        // The fixture book speaks eight chunks as the narrator or Tom and two as the unknown speaker.
        Assert.Equal(8, chunks.Count(chunk => chunk.Provider == EdgeProvider.ProviderId));
        Assert.Equal(2, chunks.Count(chunk => chunk.Provider == ScriptedProviderDescriptions.WavProviderId));
        Assert.Equal(2, ConversionTestSupport.PartFiles(ready).Length);
    }

    [Fact]
    public async Task A_provider_runs_at_its_own_width()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-wide");
        var threeArrived = new CountdownEvent(3);
        int calls = 0;
        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) <= 3)
                    threeArrived.Signal();
                if (!threeArrived.Wait(Wait, CancellationToken.None))
                    throw new TimeoutException("Three Phonon requests never ran at the same time.");
                return Wav(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.Wav with { UsableConcurrency = 3 });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 5,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(3, provider.MaxInFlight);
        Assert.Equal(3, status.Widths.Cpu);
        Assert.Equal(0, status.Widths.Online);
        Assert.Equal(0, status.Widths.Gpu);
        Assert.Equal(3, status.Widths.Total);
    }

    [Fact]
    public async Task One_blocked_group_never_starves_another()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-groups-blocked");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (ReadyWorkflow ready, _, ScriptedProvider phonon) = MixedBook(
            caseDirectory,
            phononWrite: Gated(Wav, peer: release.Task));
        Dictionary<string, string> providerByRole = ProviderByRole(ready);
        int edgeChunks = Plan(ready).Count(chunk => providerByRole[chunk.Role] == EdgeProvider.ProviderId);
        var progress = new CollectingProgress(
            report => report.Stage == "synthesizing" && report.CompletedChunks >= edgeChunks);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, progress);
        try
        {
            bool edgeFinished = await Task.WhenAny(progress.Signalled, Task.Delay(Wait)) == progress.Signalled;
            Assert.True(edgeFinished, $"Edge's {edgeChunks} chunks never committed while Phonon was blocked.");
        }
        finally
        {
            release.TrySetResult();
        }
        await run.WaitAsync(Wait);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(status.TotalChunks, status.CompletedChunks);
        Assert.Equal(2, ConversionTestSupport.PartFiles(ready).Length);
        Assert.True(phonon.Requests.Count > 0, "The blocked provider never received the released chunk.");
    }

    /// <summary>
    /// A ready book whose narrator and character speak through Edge and whose unknown speaker
    /// speaks through the scripted Phonon provider, so each provider owns one batch.
    /// </summary>
    private static (ReadyWorkflow Ready, ScriptedProvider Edge, ScriptedProvider Phonon) MixedBook(
        string caseDirectory,
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult>? edgeWrite = null,
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult>? phononWrite = null,
        int edgeWidth = 2,
        int phononWidth = 2,
        int requestedConcurrency = 2)
    {
        var edge = new ScriptedProvider(
            CombinedCatalog(),
            edgeWrite ?? Mp3,
            ScriptedProviderDescriptions.EdgeWithConcurrency(edgeWidth));
        var phonon = new ScriptedProvider(
            CombinedCatalog(),
            phononWrite ?? Wav,
            ScriptedProviderDescriptions.Wav with { UsableConcurrency = phononWidth });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, edge, requestedConcurrency: requestedConcurrency, extraProviders: [phonon]);
        CastRole unknownSpeaker = ready.Workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.UnknownSpeaker);
        ready.Workflow.AssignVoice(unknownSpeaker, new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice), CastingChoices.None);
        return (ready, edge, phonon);
    }

    /// <summary>
    /// Every voice of both scripted providers, because the cast names one of each, plus the two
    /// gendered offline voices the fixed fallback rows reserve.
    /// </summary>
    private static TtsCatalogResult CombinedCatalog() =>
        Catalog(EdgeProvider.ProviderId, ScriptedProviderDescriptions.WavProviderId);

    /// <summary>The voice catalog of the named providers, each publishing the fixture's voices.</summary>
    private static TtsCatalogResult Catalog(params string[] providerIds)
    {
        string[] voices = [ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice];
        return new TtsCatalogResult(
            [
                .. providerIds.SelectMany(providerId =>
                    ConversionTestSupport.CatalogForProvider(providerId, voices).Records),
                .. ScriptedProviderDescriptions.FallbackVoices().Records,
            ],
            "fixture-catalog-1",
            DateTimeOffset.UnixEpoch);
    }

    /// <summary>Assigns the named roles to the named providers with the fixture's voice ids.</summary>
    private static void Assign(BookWorkflow workflow, params (CastRoleKind Kind, string Provider)[] voices)
    {
        foreach ((CastRoleKind kind, string provider) in voices)
        {
            CastRole role = workflow.ReadSnapshot().Cast.Roles.Single(item => item.Kind == kind);
            string voiceId = kind switch
            {
                CastRoleKind.Narrator => ReadyBook.NarratorVoice,
                CastRoleKind.UnknownSpeaker => ReadyBook.UnknownVoice,
                CastRoleKind.FallbackFemale => ScriptedProviderDescriptions.FemaleFallbackVoice,
                CastRoleKind.FallbackMale => ScriptedProviderDescriptions.MaleFallbackVoice,
                _ => ReadyBook.TomVoice,
            };
            workflow.AssignVoice(role, new VoiceReference(provider, voiceId), CastingChoices.None);
        }
    }

    /// <summary>A pinned MP3 chunk.</summary>
    private static readonly Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Mp3 =
        ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);

    /// <summary>A pinned WAV chunk.</summary>
    private static readonly Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Wav =
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400);

    /// <summary>Announces the request, then waits for the peer group's first request.</summary>
    private static Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Gated(
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> write,
        TaskCompletionSource? arrived = null,
        Task? peer = null)
    {
        return (request, settings, cancellation) =>
        {
            arrived?.TrySetResult();
            if (peer is not null && !peer.Wait(Wait, CancellationToken.None))
                throw new TimeoutException("The peer gate timed out, so the two groups never overlapped.");
            return write(request, settings, cancellation);
        };
    }

    /// <summary>Providers in plan order: each provider's lowest chunk index first.</summary>
    private static string[] ExpectedBlocks(ReadyWorkflow ready)
    {
        Dictionary<string, string> providerByRole = ProviderByRole(ready);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. Plan(ready).Select(chunk => providerByRole[chunk.Role]).Where(seen.Add)];
    }

    /// <summary>The consecutive provider blocks a shared request log records.</summary>
    private static string[] Blocks(IReadOnlyList<string> log)
    {
        var blocks = new List<string>();
        foreach (string entry in log.Where(entry => entry.StartsWith("request:", StringComparison.Ordinal)))
        {
            string provider = entry["request:".Length..];
            if (blocks.Count == 0 || blocks[^1] != provider)
                blocks.Add(provider);
        }
        return [.. blocks];
    }

    /// <summary>The chunk stream the run will plan, from the inputs before the book is cleared.</summary>
    private static IReadOnlyList<SynthesisChunk> Plan(ReadyWorkflow ready) =>
        SynthesisChunkPlanner.Plan(
            ready.Workflow.ReadSnapshot().Import!.IncludedChapters,
            ready.Analysis,
            Math.Min(EdgeProvider.ChunkLimitCharacters, ScriptedProviderDescriptions.Wav.ChunkLimitCharacters));

    /// <summary>The provider each cast role's voice names, keyed by the role key a chunk carries.</summary>
    private static Dictionary<string, string> ProviderByRole(ReadyWorkflow ready) =>
        ready.Workflow.ReadSnapshot().Cast.RoleStates
            .Where(state => state.Assignment is not null)
            .ToDictionary(
                state => state.Role.RoleKey,
                state => state.Assignment!.Voice.Provider,
                StringComparer.Ordinal);
}
