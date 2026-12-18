using System.Diagnostics;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The background warm-up over the real preview cache module: it fills exactly the providers whose
/// latest catalog read succeeded, skips what the cache already holds, never exceeds a provider's
/// usable concurrency, and pauses for a conversion and for the user's preview. The first synthesis
/// failure stops only its provider, names it once, and keeps what landed, while a stopped pass
/// cancels in flight and leaves the cache as it was.
/// </summary>
public sealed partial class PreviewWarmupTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Sonia = new("edge", "en-GB-SoniaNeural");
    private static readonly VoiceReference Guy = new("edge", "en-US-GuyNeural");
    private static readonly VoiceReference Jenny = new("edge", "en-US-JennyNeural");
    private static readonly VoiceReference Libby = new("edge", "en-GB-LibbyNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);
    private static readonly VoiceReference ThirdFallback = new("phonon", "fallback-extra");

    private const string PackageRevision = "pkg-1";
    private static readonly AccentSelection DefaultAccents = new(Us: true, Uk: true, Other: false);

    [Fact]
    public async Task Only_the_providers_whose_read_succeeded_are_filled()
    {
        string dataRoot = DataRoot("warmup-succeeded");
        ScriptedProvider edge = EdgeProvider();
        ScriptedProvider wav = WavProvider();
        TtsProviderRegistry providers = Registry(edge, wav);
        PreviewWorkPriority priority = new();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, priority);

        warmup.Start(
            Catalog(Aria, Ryan, FemaleFallback, MaleFallback),
            ["edge"],
            Revisions("edge", "phonon"),
            DefaultAccents,
            []);

        await warmup.WaitForIdleAsync();

        Assert.Equal(2, warmup.Total);
        Assert.Equal(2, warmup.Completed);
        Assert.False(warmup.IsRunning);
        Assert.Equal(2, edge.Requests.Count);
        // The provider whose read failed is never warmed, so it is never asked to synthesize.
        Assert.Empty(wav.Requests);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Ryan)));
        Assert.False(Directory.Exists(Path.Combine(dataRoot, "previews", "phonon")));
    }

    [Fact]
    public async Task Only_accent_allowed_and_cast_held_voices_are_warmed()
    {
        string dataRoot = DataRoot("warmup-scope");
        ScriptedProvider edge = EdgeProvider();
        TtsProviderRegistry providers = Registry(edge);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        // A recording from a broader pass survives the narrowed selection, because narrowing never
        // deletes derived speech.
        string cached = EntryPath(dataRoot, edge, Ryan);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, [9, 9, 9]);

        warmup.Start(
            CatalogWithAccents(
                (Aria, VoiceAccent.Us),
                (Ryan, VoiceAccent.Uk),
                (Sonia, VoiceAccent.Uk),
                (Guy, VoiceAccent.Unknown)),
            ["edge"],
            Revisions("edge"),
            new AccentSelection(Us: true, Uk: false, Other: false),
            [Guy, Aria]);

        await warmup.WaitForIdleAsync();

        // Aria is admitted and held, so the hold never makes her a second item; Guy is held
        // although his accent is excluded; both UK voices are neither admitted nor held.
        Assert.Equal(2, warmup.Total);
        Assert.Equal(2, warmup.Completed);
        Assert.Equal(2, edge.Requests.Count);
        Assert.Contains(edge.Requests, request => request.Voice == Aria);
        Assert.Contains(edge.Requests, request => request.Voice == Guy);
        Assert.DoesNotContain(edge.Requests, request => request.Voice == Ryan);
        Assert.DoesNotContain(edge.Requests, request => request.Voice == Sonia);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Guy)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, Sonia)));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(cached));
    }

    [Fact]
    public async Task Every_missing_entry_is_filled_existing_ones_are_untouched_and_a_lane_keeps_its_width()
    {
        string dataRoot = DataRoot("warmup-fill");
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, _, cancellation) =>
            {
                if (Interlocked.Increment(ref entered) == 2)
                    secondEntered.TrySetResult();
                release.Task.Wait(cancellation);
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, [1, 2, 3, 4]);
                return ScriptedProvider.Result(request, frames: 10);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(2));
        TtsProviderRegistry providers = Registry(edge);
        PreviewWorkPriority priority = new();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, priority);
        string existing = EntryPath(dataRoot, edge, Aria);
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.WriteAllBytes(existing, [9, 9, 9]);

        warmup.Start(
            Catalog(Aria, Ryan, Sonia, Guy, Jenny, Libby),
            ["edge"],
            Revisions("edge"),
            DefaultAccents,
            []);

        // Two workers are in flight and both are held: the lane never runs wider than its width.
        await secondEntered.Task;
        Assert.Equal(2, edge.MaxInFlight);
        release.TrySetResult();
        await warmup.WaitForIdleAsync();

        Assert.Equal(5, warmup.Total);
        Assert.Equal(5, warmup.Completed);
        Assert.Equal(5, edge.Requests.Count);
        Assert.True(edge.MaxInFlight <= 2);
        foreach (VoiceReference voice in new[] { Ryan, Sonia, Guy, Jenny, Libby })
            Assert.True(File.Exists(EntryPath(dataRoot, edge, voice)), voice.VoiceId);
        // The entry the cache already held was not a work item and was never rewritten.
        Assert.Equal([9, 9, 9], File.ReadAllBytes(existing));
    }

    [Fact]
    public async Task A_conversion_in_flight_pauses_the_pass_until_it_settles()
    {
        string dataRoot = DataRoot("warmup-conversion");
        ScriptedProvider edge = EdgeProvider();
        TtsProviderRegistry providers = Registry(edge);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool conversionInFlight = true;
        PreviewWarmup warmup = Warmup(
            Store(dataRoot, providers),
            providers,
            new PreviewWorkPriority(),
            () => conversionInFlight,
            cancellation =>
            {
                waiting.TrySetResult();
                return idle.Task.WaitAsync(cancellation);
            });

        warmup.Start(Catalog(Aria), ["edge"], Revisions("edge"), DefaultAccents, []);

        await waiting.Task;
        Assert.Empty(edge.Requests);
        Assert.True(warmup.IsRunning);

        conversionInFlight = false;
        idle.TrySetResult();
        await warmup.WaitForIdleAsync();

        Assert.Single(edge.Requests);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
    }

    [Fact]
    public async Task A_user_preview_goes_ahead_and_warmup_never_synthesizes_beside_one()
    {
        string dataRoot = DataRoot("warmup-user");
        PreviewWorkPriority priority = new();
        Assert.False(priority.IsUserActive);
        Assert.True(priority.WaitForUserAsync(CancellationToken.None).IsCompleted);
        int sawUserActive = 0;
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, settings, cancellation) =>
            {
                if (priority.IsUserActive)
                    Interlocked.Exchange(ref sawUserActive, 1);
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        TtsProviderRegistry providers = Registry(edge);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, priority);
        TtsCatalogResult catalog = Catalog(Aria, Ryan);

        IDisposable first = priority.BeginUser();
        IDisposable second = priority.BeginUser();
        Assert.True(priority.IsUserActive);
        Task wait = priority.WaitForUserAsync(CancellationToken.None);
        Assert.False(wait.IsCompleted);

        warmup.Start(catalog, ["edge"], Revisions("edge"), DefaultAccents, []);
        Assert.True(warmup.IsRunning);

        // Disposing twice releases once, and the first preview's end does not end the second's turn.
        first.Dispose();
        first.Dispose();
        Assert.False(wait.IsCompleted);
        Assert.True(priority.IsUserActive);

        second.Dispose();
        await wait;
        Assert.False(priority.IsUserActive);
        Assert.True(priority.WaitForUserAsync(CancellationToken.None).IsCompleted);

        await warmup.WaitForIdleAsync();

        Assert.Equal(0, Volatile.Read(ref sawUserActive));
        Assert.Equal(2, edge.Requests.Count);
        Assert.Equal(2, warmup.Completed);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Ryan)));

        using IDisposable held = priority.BeginUser();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => priority.WaitForUserAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task Stop_cancels_an_in_flight_synthesis_and_returns_with_the_pass_stopped()
    {
        string dataRoot = DataRoot("warmup-stop");
        var provider = new BlockingProvider();
        TtsProviderRegistry providers = Registry(provider);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());

        warmup.Start(Catalog(Aria), ["edge"], Revisions("edge"), DefaultAccents, []);
        await provider.Entered;

        warmup.Stop();

        Assert.False(warmup.IsRunning);
        Assert.True(provider.ObservedCancellation);
        await warmup.WaitForIdleAsync();
        Assert.False(File.Exists(EntryPath(dataRoot, provider, Aria)));
    }

    [Fact]
    public async Task Stop_does_not_wait_on_a_synchronous_marshal_while_the_pass_runs()
    {
        string dataRoot = DataRoot("warmup-stop-post");
        int uiThread = Environment.CurrentManagedThreadId;
        using var release = new ManualResetEventSlim(false);
        int blockedMarshals = 0;
        void Marshal(Action action)
        {
            if (Environment.CurrentManagedThreadId == uiThread)
            {
                action();
                return;
            }
            Interlocked.Increment(ref blockedMarshals);
            release.Wait(TimeSpan.FromSeconds(30));
            action();
        }
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
                secondEntered.TrySetResult();
                using CancellationTokenRegistration registration = cancellation.Register(
                    () => cancellationObserved.TrySetResult());
                cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidOperationException("A cancelled synthesis never returns a recording.");
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(2));
        TtsProviderRegistry providers = Registry(edge);
        PreviewWarmup warmup = Warmup(
            Store(dataRoot, providers),
            providers,
            new PreviewWorkPriority(),
            marshal: Marshal,
            post: action => action());

        warmup.Start(Catalog(Aria, Ryan), ["edge"], Revisions("edge"), DefaultAccents, []);
        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        uiThread = Environment.CurrentManagedThreadId;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            warmup.Stop();
            stopwatch.Stop();
        }
        finally
        {
            release.Set();
        }
        await warmup.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"Stop waited {stopwatch.Elapsed} on the synchronous marshal.");
        Assert.Equal(0, Volatile.Read(ref blockedMarshals));
        Assert.True(cancellationObserved.Task.IsCompletedSuccessfully);
        Assert.False(warmup.IsRunning);
    }

    [Fact]
    public async Task A_start_during_a_pass_runs_after_it_without_cancelling_its_synthesis()
    {
        string dataRoot = DataRoot("warmup-queued");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, settings, cancellation) =>
            {
                entered.TrySetResult();
                release.Task.Wait(cancellation);
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        TtsProviderRegistry providers = Registry(edge);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());

        warmup.Start(Catalog(Aria), ["edge"], Revisions("edge"), DefaultAccents, []);
        await entered.Task;
        Assert.True(warmup.IsRunning);

        // The newest request waits for the pass in flight rather than cancelling its synthesis.
        warmup.Start(Catalog(Ryan, Sonia), ["edge"], Revisions("edge"), DefaultAccents, []);
        release.TrySetResult();
        await warmup.WaitForIdleAsync();

        Assert.Equal(3, edge.Requests.Count);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Ryan)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Sonia)));
        Assert.Equal(2, warmup.Total);
        Assert.Equal(2, warmup.Completed);
    }

    [Fact]
    public async Task A_custom_voice_never_warms_up_while_a_built_in_voice_on_its_provider_still_does()
    {
        string dataRoot = DataRoot("warmup-custom");
        ScriptedProvider edge = EdgeProvider();
        TtsProviderRegistry providers = Registry(edge);
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        VoiceReference customCherie = new("edge", "custom-cherie");
        VoiceReference customNoir = new("edge", "custom-noir");

        warmup.Start(
            CatalogWithCustom(),
            ["edge"],
            Revisions("edge"),
            new AccentSelection(Us: false, Uk: false, Other: false),
            [Aria, customCherie]);

        await warmup.WaitForIdleAsync();

        // The held built-in voice warms although its accent box is off; a custom voice is never
        // work, not even one a cast role holds, because its preview synthesizes on demand.
        Assert.Equal(1, warmup.Total);
        Assert.Equal(1, warmup.Completed);
        Assert.Equal([Aria], edge.Requests.Select(request => request.Voice).ToArray());
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, customCherie)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, customNoir)));
    }

    private static TtsCatalogResult CatalogWithCustom() => new(
        [
            CustomBuiltinRecord(Aria, VoiceAccent.Us),
            CustomBuiltinRecord(new VoiceReference("edge", "custom-cherie"), VoiceAccent.Unknown, builtIn: false, accentCode: "FR"),
            CustomBuiltinRecord(new VoiceReference("edge", "custom-noir"), VoiceAccent.Unknown, builtIn: false),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord CustomBuiltinRecord(
        VoiceReference voice, VoiceAccent accent, bool builtIn = true, string? accentCode = null) => new(
            voice,
            BuiltIn: builtIn,
            voice.VoiceId,
            Description: null,
            VoiceGender.Female,
            accent,
            SourceRevision: PackageRevision,
            Available: true,
            ProblemReason: null,
            AccentCode: accentCode);

    private static string DataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static PreviewStore Store(string dataRoot, TtsProviderRegistry providers) =>
        new(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence);

    private static TtsProviderRegistry Registry(params ITtsProvider[] providers) => new(providers);

    private static ScriptedProvider EdgeProvider() =>
        new(EmptyCatalog(), ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));

    private static ScriptedProvider WavProvider() =>
        new(EmptyCatalog(), ScriptedProvider.WavWriting([1, 2, 3, 4], declaredSamples: 4), ScriptedProviderDescriptions.Wav);

    private static PreviewWarmup Warmup(
        PreviewStore store,
        TtsProviderRegistry providers,
        PreviewWorkPriority priority,
        Func<bool>? conversionInFlight = null,
        Func<CancellationToken, Task>? waitForConversionIdle = null,
        Action<Action>? marshal = null,
        Action<Action>? post = null)
    {
        return new PreviewWarmup(
            store,
            providers,
            priority,
            conversionInFlight ?? (() => false),
            waitForConversionIdle ?? (_ => Task.CompletedTask),
            marshal ?? (action => action()),
            post);
    }

    private static TtsCatalogResult Catalog(params VoiceReference[] voices) =>
        CatalogWithAccents([.. voices.Select(voice => (voice, VoiceAccent.Us))]);

    private static TtsCatalogResult CatalogWithAccents(params (VoiceReference Voice, VoiceAccent Accent)[] voices) => new(
        [
            .. voices.Select(entry => new VoiceCatalogRecord(
                entry.Voice,
                BuiltIn: true,
                entry.Voice.VoiceId,
                Description: null,
                VoiceGender.Female,
                entry.Accent,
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
    /// A provider whose synthesis blocks until its token is cancelled, so a stopped pass is
    /// proved by the cancellation the provider observes rather than by a timed guess.
    /// </summary>
    private sealed class BlockingProvider : ITtsProvider
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _cancelled;

        public Task Entered => _entered.Task;

        public bool ObservedCancellation => Volatile.Read(ref _cancelled) != 0;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => EmptyCatalog();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            _entered.TrySetResult();
            cancellation.WaitHandle.WaitOne();
            Interlocked.Exchange(ref _cancelled, 1);
            cancellation.ThrowIfCancellationRequested();
            throw new InvalidOperationException("A cancelled synthesis never returns a recording.");
        }
    }
}
