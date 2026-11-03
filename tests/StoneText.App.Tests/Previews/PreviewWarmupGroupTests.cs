using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// Preview warm-up follows the conversion's synthesis groups and batches: providers that share a
/// group warm one batch at a time, the outgoing provider's resident workers are released at the
/// batch boundary, and providers of different groups still warm at the same time.
/// </summary>
public sealed class PreviewWarmupGroupTests
{
    private const string PackageRevision = "pkg-1";
    private static readonly AccentSelection DefaultAccents = new(Us: true, Uk: true, Other: false);

    [Fact]
    public async Task Cuda_providers_share_one_batch_at_a_time_and_release_at_the_boundary()
    {
        string dataRoot = DataRoot("warmup-group-cuda");
        var probe = new Probe();
        ScriptedProvider first = CudaProvider(probe, "cuda-a");
        ScriptedProvider second = CudaProvider(probe, "cuda-b");
        TtsProviderRegistry providers = new(first, second);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers);
        VoiceReference a1 = new("cuda-a", "a-1");
        VoiceReference a2 = new("cuda-a", "a-2");
        VoiceReference a3 = new("cuda-a", "a-3");
        VoiceReference b1 = new("cuda-b", "b-1");
        VoiceReference b2 = new("cuda-b", "b-2");

        warmup.Start(
            Catalog(a1, a2, a3, b1, b2),
            ["cuda-a", "cuda-b"],
            Revisions("cuda-a", "cuda-b"),
            DefaultAccents,
            []);

        await warmup.WaitForIdleAsync();

        // The two providers share the GPU group: never a request from both in flight at once.
        Assert.Equal(1, probe.MaxInFlight);
        IReadOnlyList<string> events = probe.Events;
        int firstRequest = IndexOf(events, "cuda-a:a-1:request");
        int lastRequest = LastIndexOf(events, "cuda-a:", ":request");
        int release = IndexOf(events, "cuda-a:release");
        int nextRequest = IndexOf(events, "cuda-b:b-1:request");
        Assert.True(firstRequest >= 0, "the first provider never synthesized");
        Assert.True(release > lastRequest, "the release did not follow the batch's last request");
        Assert.True(release < nextRequest, "the next provider started before the boundary release");
        // The first batch is one contiguous block: no request of the second provider inside it.
        for (int index = firstRequest; index <= lastRequest; index++)
            Assert.DoesNotContain("cuda-b:", events[index], StringComparison.Ordinal);
        Assert.Equal(1, first.ReleaseCount);
        Assert.Equal(1, second.ReleaseCount);
        Assert.Equal(5, warmup.Completed);
        foreach (VoiceReference voice in new[] { a1, a2, a3 })
            Assert.True(File.Exists(EntryPath(dataRoot, first, voice)), voice.VoiceId);
        foreach (VoiceReference voice in new[] { b1, b2 })
            Assert.True(File.Exists(EntryPath(dataRoot, second, voice)), voice.VoiceId);
    }

    [Fact]
    public async Task An_online_provider_and_a_cuda_provider_warm_at_the_same_time()
    {
        string dataRoot = DataRoot("warmup-group-concurrent");
        var probe = new Probe();
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int[] entered = [0];
        ScriptedProvider online = GatedProvider(
            probe, "online-a", ScriptedProviderDescriptions.Online("online-a"), bothEntered, entered);
        ScriptedProvider cuda = GatedProvider(
            probe, "cuda-a", ScriptedProviderDescriptions.Cuda("cuda-a"), bothEntered, entered);
        TtsProviderRegistry providers = new(online, cuda);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers);
        VoiceReference onlineVoice = new("online-a", "o-1");
        VoiceReference cudaVoice = new("cuda-a", "c-1");

        warmup.Start(
            Catalog(onlineVoice, cudaVoice),
            ["online-a", "cuda-a"],
            Revisions("online-a", "cuda-a"),
            DefaultAccents,
            []);

        await warmup.WaitForIdleAsync();

        // The mutual gate only opens when both groups have a request in flight together.
        Assert.True(bothEntered.Task.IsCompletedSuccessfully);
        Assert.Equal(2, probe.MaxInFlight);
        Assert.Equal(2, warmup.Completed);
        Assert.True(File.Exists(EntryPath(dataRoot, online, onlineVoice)));
        Assert.True(File.Exists(EntryPath(dataRoot, cuda, cudaVoice)));
    }

    [Fact]
    public async Task A_single_provider_releases_once_after_its_batch_completes()
    {
        string dataRoot = DataRoot("warmup-group-release");
        var probe = new Probe();
        ScriptedProvider provider = CudaProvider(probe, "cuda-a", usableConcurrency: 2);
        TtsProviderRegistry providers = new(provider);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers);
        VoiceReference first = new("cuda-a", "a-1");
        VoiceReference second = new("cuda-a", "a-2");

        warmup.Start(Catalog(first, second), ["cuda-a"], Revisions("cuda-a"), DefaultAccents, []);

        await warmup.WaitForIdleAsync();

        Assert.Equal(1, provider.ReleaseCount);
        IReadOnlyList<string> events = probe.Events;
        int release = IndexOf(events, "cuda-a:release");
        Assert.True(release > LastIndexOf(events, "cuda-a:", ":request"));
        Assert.Equal(2, warmup.Completed);
        Assert.True(File.Exists(EntryPath(dataRoot, provider, first)));
        Assert.True(File.Exists(EntryPath(dataRoot, provider, second)));
    }

    private static ScriptedProvider CudaProvider(Probe probe, string providerId, int usableConcurrency = 1) => new(
        EmptyCatalog(),
        (request, settings, cancellation) => Run(probe, providerId, request, settings, cancellation),
        ScriptedProviderDescriptions.Cuda(providerId, usableConcurrency),
        () => probe.Release(providerId));

    /// <summary>
    /// A provider whose first request waits for the other group's first request, with a timeout that
    /// fails the pass rather than hanging when the groups never run together.
    /// </summary>
    private static ScriptedProvider GatedProvider(
        Probe probe,
        string providerId,
        TtsProviderDescription description,
        TaskCompletionSource gate,
        int[] entered) => new(
        EmptyCatalog(),
        (request, settings, cancellation) =>
        {
            probe.Enter(providerId, request.Voice.VoiceId);
            try
            {
                if (Interlocked.Increment(ref entered[0]) == 2)
                    gate.TrySetResult();
                if (!gate.Task.Wait(TimeSpan.FromSeconds(10), cancellation))
                    throw new TimeoutException($"The {providerId} group never ran beside the other group.");
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            }
            finally
            {
                probe.Exit();
            }
        },
        description);

    private static TtsSynthesisResult Run(
        Probe probe,
        string providerId,
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation)
    {
        probe.Enter(providerId, request.Voice.VoiceId);
        try
        {
            return ScriptedProvider.WavWriting([1, 2, 3, 4], declaredSamples: 4)(request, settings, cancellation);
        }
        finally
        {
            probe.Exit();
        }
    }

    private static int IndexOf(IReadOnlyList<string> events, string entry)
    {
        for (int index = 0; index < events.Count; index++)
            if (string.Equals(events[index], entry, StringComparison.Ordinal))
                return index;
        return -1;
    }

    private static int LastIndexOf(IReadOnlyList<string> events, string prefix, string suffix)
    {
        for (int index = events.Count - 1; index >= 0; index--)
        {
            string entry = events[index];
            if (entry.StartsWith(prefix, StringComparison.Ordinal) && entry.EndsWith(suffix, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private static string DataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static PreviewStore Store(string dataRoot, TtsProviderRegistry providers) =>
        new(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence);

    private static PreviewWarmup Warmup(PreviewStore store, TtsProviderRegistry providers) => new(
        store,
        providers,
        new PreviewWorkPriority(),
        () => false,
        _ => Task.CompletedTask,
        action => action());

    private static TtsCatalogResult Catalog(params VoiceReference[] voices) => new(
        [
            .. voices.Select(voice => new VoiceCatalogRecord(
                voice,
                BuiltIn: true,
                voice.VoiceId,
                Description: null,
                VoiceGender.Female,
                VoiceAccent.Us,
                SourceRevision: "fixture-catalog-1",
                Available: true,
                ProblemReason: null)),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static TtsCatalogResult EmptyCatalog() => new([], "fixture-catalog-1", DateTimeOffset.UnixEpoch);

    private static Dictionary<string, string> Revisions(params string[] providerIds) =>
        providerIds.ToDictionary(providerId => providerId, _ => PackageRevision, StringComparer.Ordinal);

    private static string EntryPath(string dataRoot, ITtsProvider provider, VoiceReference voice)
    {
        var cache = new PreviewCache(dataRoot);
        var store = new PreviewStore(cache, new TtsProviderRegistry(provider), CastingViewModel.PreviewSentence);
        PreviewVoice described = store.Describe(voice, PackageRevision);
        return cache.EntryPath(described.Key, described.Container);
    }

    /// <summary>
    /// A shared event log plus the cross-provider in-flight high-water mark, so a test can prove
    /// batch boundaries and that two providers never synthesize beside each other.
    /// </summary>
    private sealed class Probe
    {
        private readonly List<string> _events = [];
        private int _inFlight;
        private int _maxInFlight;

        public IReadOnlyList<string> Events
        {
            get
            {
                lock (_events)
                    return _events.ToArray();
            }
        }

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public void Enter(string providerId, string voiceId)
        {
            lock (_events)
                _events.Add($"{providerId}:{voiceId}:request");
            int inFlight = Interlocked.Increment(ref _inFlight);
            int max = Volatile.Read(ref _maxInFlight);
            while (inFlight > max)
            {
                int observed = Interlocked.CompareExchange(ref _maxInFlight, inFlight, max);
                if (observed == max)
                    break;
                max = observed;
            }
        }

        public void Exit() => Interlocked.Decrement(ref _inFlight);

        public void Release(string providerId)
        {
            lock (_events)
                _events.Add($"{providerId}:release");
        }
    }
}
