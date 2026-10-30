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
/// A book whose cast spans several speech providers. Each participating provider owns one
/// synthesis lane as wide as its own usable concurrency, so one provider's ceiling never narrows
/// another's. The lanes share one ordered chunk plan, and each lane's cursor walks that whole plan
/// and steps over the chunks another provider owns, so neither lane can consume the other's work.
/// </summary>
public sealed class SynthesisLaneTests
{
    private static TimeSpan Wait => TimeSpan.FromSeconds(20);

    [Fact]
    public async Task A_mixed_book_advances_both_providers_at_once()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lanes-both");
        var edgeArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phononArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (ReadyWorkflow ready, ScriptedProvider edge, ScriptedProvider phonon) = MixedBook(
            caseDirectory,
            edgeWrite: Gated(Mp3, edgeArrived, phononArrived.Task),
            phononWrite: Gated(Wav, phononArrived, edgeArrived.Task),
            requestedConcurrency: 2);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        // Each gate holds its request until the other lane's first request arrives, so reaching
        // the end proves both providers synthesized at the same time.
        Assert.True(edge.MaxInFlight >= 1, "Edge never synthesized while Phonon held a request.");
        Assert.True(phonon.MaxInFlight >= 1, "Phonon never synthesized while Edge held a request.");
        Assert.Equal(6, edge.Requests.Count);
        Assert.Equal(2, phonon.Requests.Count);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(4, status.EffectiveConcurrency);
        Assert.False(status.ConcurrencyCapped);
    }

    [Fact]
    public async Task Every_committed_chunk_records_the_provider_of_its_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lanes-providers");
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
            Assert.Equal(ContainerOf(provider), Path.GetExtension(chunk.RelativeNativePath));
            string? nativePath = captured.RecordedNativeAudio(chunk.RelativeNativePath);
            Assert.NotNull(nativePath);
            Assert.True(File.Exists(nativePath), nativePath);
        }

        // The fixture book speaks six chunks as the narrator or Tom and two as the unknown speaker.
        Assert.Equal(6, chunks.Count(chunk => chunk.Provider == EdgeProvider.ProviderId));
        Assert.Equal(2, chunks.Count(chunk => chunk.Provider == ScriptedProviderDescriptions.WavProviderId));
        Assert.Equal(2, ConversionTestSupport.PartFiles(ready).Length);
    }

    [Fact]
    public async Task A_wide_provider_keeps_its_own_width_beside_a_narrow_one()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lanes-wide");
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
        Assert.Equal(3, status.EffectiveConcurrency);
        Assert.True(status.ConcurrencyCapped);

        string mixedDirectory = WorkPaths.NewCaseDirectory("conversion-lanes-narrow");
        var twoArrived = new CountdownEvent(2);
        int edgeCalls = 0;
        (ReadyWorkflow mixed, ScriptedProvider narrowEdge, ScriptedProvider narrowPhonon) = MixedBook(
            mixedDirectory,
            edgeWrite: (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref edgeCalls) <= 2)
                    twoArrived.Signal();
                if (!twoArrived.Wait(Wait, CancellationToken.None))
                    throw new TimeoutException("Two Edge requests never ran at the same time.");
                return Mp3(request, settings, cancellation);
            },
            phononWidth: 1,
            requestedConcurrency: 5);

        await mixed.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(2, narrowEdge.MaxInFlight);
        Assert.Equal(1, narrowPhonon.MaxInFlight);
        Assert.Equal(3, mixed.Workflow.ReadSnapshot().Conversion.EffectiveConcurrency);
    }

    [Fact]
    public async Task One_blocked_lane_never_starves_the_other()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lanes-blocked");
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
    /// speaks through the scripted Phonon provider, so the run has one lane per provider.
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
        ready.Workflow.AssignVoice(
            unknownSpeaker,
            new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice));
        return (ready, edge, phonon);
    }

    /// <summary>
    /// Every voice of both scripted providers, because the cast names one of each, plus the two
    /// gendered offline voices the fixed fallback rows reserve.
    /// </summary>
    private static TtsCatalogResult CombinedCatalog()
    {
        string[] voices = [ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice];
        return new TtsCatalogResult(
            [
                .. ConversionTestSupport.CatalogForProvider(EdgeProvider.ProviderId, voices).Records,
                .. ConversionTestSupport.CatalogForProvider(ScriptedProviderDescriptions.WavProviderId, voices).Records,
                .. ScriptedProviderDescriptions.FallbackVoices().Records,
            ],
            "fixture-catalog-1",
            DateTimeOffset.UnixEpoch);
    }

    /// <summary>The synthesis body a mixed-book Edge lane writes a pinned MP3 chunk with.</summary>
    private static readonly Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Mp3 =
        ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);

    /// <summary>The synthesis body a mixed-book Phonon lane writes a pinned WAV chunk with.</summary>
    private static readonly Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Wav =
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400);

    /// <summary>
    /// Wraps a synthesis body so each request announces itself and then waits for the other lane's
    /// first request. Two lanes that never overlap fail the wait loudly instead of hanging.
    /// </summary>
    private static Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> Gated(
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> write,
        TaskCompletionSource? arrived = null,
        Task? peer = null)
    {
        return (request, settings, cancellation) =>
        {
            arrived?.TrySetResult();
            if (peer is not null && !peer.Wait(Wait, CancellationToken.None))
                throw new TimeoutException("The peer gate timed out, so the two lanes never overlapped.");
            return write(request, settings, cancellation);
        };
    }

    /// <summary>
    /// The chunk stream the conversion will plan, computed from the same inputs before the run
    /// clears the book. The limit is the narrowest participating provider's, which is how the
    /// workflow plans one stream for every lane.
    /// </summary>
    private static IReadOnlyList<SynthesisChunk> Plan(ReadyWorkflow ready) =>
        SynthesisChunkPlanner.Plan(
            ready.Workflow.ReadSnapshot().Import!.Chapters.Where(chapter => chapter.Included).ToArray(),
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

    /// <summary>The file extension of the native container the given provider writes.</summary>
    private static string ContainerOf(string providerId) =>
        providerId == ScriptedProviderDescriptions.WavProviderId
            ? "." + ScriptedProviderDescriptions.WavFormat.Container
            : "." + EdgeProvider.NativeFormat.Container;
}
