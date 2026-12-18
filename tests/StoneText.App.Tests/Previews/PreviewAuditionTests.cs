using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The audition's behaviour over one preview cache and one scripted player, with no workflow and
/// no imported book: a miss synthesizes into the provider's folder through a temporary that is
/// renamed into place, the committed entry is what plays, a second identical click is a hit with
/// no synthesis, Preparing marks a gated synthesis, a decode failure evicts the entry so the next
/// click synthesizes again, and under the book lock a hit plays while a miss is refused with the
/// lock's reason and synthesizes nothing. A failed synthesis raises the voice and its reason beside
/// the failure line; cancellation and a lock refusal raise no such event.
/// </summary>
public sealed class PreviewAuditionTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");

    private const string PackageRevision = "pkg-1";

    [Fact]
    public async Task A_miss_synthesizes_through_a_temporary_into_the_provider_folder_and_plays_the_entry()
    {
        string dataRoot = DataRoot("audition-miss");
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);

        await audition.PlayAsync(Aria);

        TtsSynthesisRequest request = Assert.Single(provider.Requests);
        string providerFolder = Path.Combine(dataRoot, "previews", "edge");
        Assert.StartsWith(providerFolder + Path.DirectorySeparatorChar, request.DestinationPath, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", request.DestinationPath, StringComparison.Ordinal);
        string entry = EntryPath(dataRoot, provider, Aria);
        Assert.Equal(entry, Assert.Single(player.OpenedPaths));
        Assert.True(File.Exists(entry));
        // The temporary is never opened and never left behind: only the rename makes an entry.
        Assert.False(File.Exists(request.DestinationPath));
        Assert.Equal(Aria, audition.Playing);
        Assert.Null(audition.Preparing);
    }

    [Fact]
    public async Task A_custom_voice_without_a_reference_clip_pool_synthesizes_the_sentence()
    {
        string dataRoot = DataRoot("audition-custom");
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10),
            ScriptedProviderDescriptions.Wav);
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);
        var custom = new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "custom-cherie");

        await audition.PlayAsync(custom);

        // A custom row with no clip pool is not reference-clip work: the audition records the
        // sentence through the provider like any built-in voice.
        TtsSynthesisRequest request = Assert.Single(provider.Requests);
        Assert.Equal(custom, request.Voice);
        string entry = EntryPath(dataRoot, provider, custom);
        Assert.Equal(entry, Assert.Single(player.OpenedPaths));
        Assert.True(File.Exists(entry));
    }

    [Fact]
    public async Task A_second_identical_click_is_a_hit_and_synthesizes_nothing()
    {
        string dataRoot = DataRoot("audition-hit");
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);

        await audition.PlayAsync(Aria);
        await audition.PlayAsync(Aria);

        Assert.Single(provider.Requests);
        string entry = EntryPath(dataRoot, provider, Aria);
        Assert.Equal(2, player.OpenedPaths.Count);
        Assert.All(player.OpenedPaths, path => Assert.Equal(entry, path));
    }

    [Fact]
    public async Task Preparing_is_set_while_a_gated_synthesis_runs_and_a_decode_failure_evicts_the_entry()
    {
        string dataRoot = DataRoot("audition-preparing");
        var provider = new GatedProvider();
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        PreviewAudition audition = Audition(dataRoot, provider, player, failed: failures.Add);
        string entry = EntryPath(dataRoot, provider, Aria);

        Task play = audition.PlayAsync(Aria);
        await provider.Entered;
        Assert.Equal(Aria, audition.Preparing);
        Assert.True(audition.IsPreparing(Aria));
        Assert.Null(audition.Playing);

        provider.Release();
        await play;

        Assert.Null(audition.Preparing);
        Assert.Equal(Aria, audition.Playing);
        Assert.True(File.Exists(entry));
        Assert.Empty(failures);

        // The committed entry cannot be decoded: it is evicted first, then the player's failure
        // is reported, and Playing clears rather than staying on a recording that never played.
        player.RaiseDecodeFailed(entry, "the file is not audio");

        Assert.False(File.Exists(entry));
        Assert.Equal(["Voice preview playback failed: the file is not audio"], failures);
        Assert.Null(audition.Playing);

        // The next click is a miss again and records the sentence once more.
        await audition.PlayAsync(Aria);

        Assert.Equal(2, provider.Requests.Count);
        Assert.True(File.Exists(entry));
    }

    [Fact]
    public async Task A_failed_synthesis_raises_the_voice_and_reason_once_alongside_the_failure_line()
    {
        string dataRoot = DataRoot("audition-synthesis-failed");
        const string Reason = "The service rejected the request.";
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            (_, _, _) => throw new TtsFailedException(
                Reason, TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest));
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        var synthesisFailures = new List<(VoiceReference Voice, string Reason)>();
        PreviewAudition audition = Audition(
            dataRoot,
            provider,
            player,
            failed: failures.Add,
            synthesisFailed: (voice, reason) => synthesisFailures.Add((voice, reason)));

        await audition.PlayAsync(Aria);

        Assert.Equal((Aria, Reason), Assert.Single(synthesisFailures));
        Assert.Equal([$"Voice preview failed: {Reason}"], failures);
        Assert.Null(audition.Playing);
        Assert.Null(audition.Preparing);
    }

    [Fact]
    public async Task A_cancelled_miss_raises_no_synthesis_failure()
    {
        string dataRoot = DataRoot("audition-synthesis-cancelled");
        var provider = new GatedProvider();
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        var synthesisFailures = new List<(VoiceReference Voice, string Reason)>();
        PreviewAudition audition = Audition(
            dataRoot,
            provider,
            player,
            failed: failures.Add,
            synthesisFailed: (voice, reason) => synthesisFailures.Add((voice, reason)));

        Task play = audition.PlayAsync(Aria);
        await provider.Entered;
        audition.Stop();
        provider.Release();
        await play;

        // The synthesis answered after the stop, so it was cancelled before the commit: a
        // cancellation is its own outcome and never a failed preview.
        Assert.Empty(synthesisFailures);
        Assert.Empty(failures);
    }

    [Fact]
    public async Task Stop_during_synthesis_keeps_the_cancellation_source_alive_until_play_unwinds()
    {
        string dataRoot = DataRoot("audition-stop-disposal");
        var provider = new StopProbeProvider();
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);

        Task play = audition.PlayAsync(Aria);
        await provider.Entered;
        Assert.Equal(Aria, audition.Preparing);

        Exception? stopFailure = Record.Exception(audition.Stop);
        provider.Release();
        await play;

        Assert.Null(stopFailure);
        Assert.Null(provider.DisposedException);
        Assert.True(provider.ObservedCancellation);
        Assert.Null(audition.Preparing);
        Assert.Null(audition.Playing);
        Assert.False(File.Exists(EntryPath(dataRoot, provider, Aria)));
    }

    [Fact]
    public async Task A_playback_failure_reports_one_line_and_clears_playing_without_evicting_the_entry()
    {
        string dataRoot = DataRoot("audition-open-failed");
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        PreviewAudition audition = Audition(dataRoot, provider, player, failed: failures.Add);
        int stateChanges = 0;
        audition.StateChanged += () => stateChanges++;

        await audition.PlayAsync(Aria);
        string entry = EntryPath(dataRoot, provider, Aria);
        Assert.Equal(Aria, audition.Playing);
        Assert.Empty(failures);
        int changesBeforeFailure = stateChanges;

        // The device cannot play the recording. The real player reports this from its background
        // task, after Open and Play returned, so the synchronous play path never sees it.
        player.RaiseOpenFailed("The audio device could not play the preview: no device");

        Assert.Equal(["Voice preview playback failed: The audio device could not play the preview: no device"], failures);
        Assert.Null(audition.Playing);
        Assert.Equal(changesBeforeFailure + 1, stateChanges);
        // Only a decode failure evicts: the recording is retained and the next click still hits.
        Assert.True(File.Exists(entry));
    }

    [Fact]
    public async Task Under_the_lock_a_hit_plays_and_a_miss_is_refused_with_the_lock_reason()
    {
        string dataRoot = DataRoot("audition-lock");
        var provider = new ScriptedProvider(
            EmptyCatalog(),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        var synthesisFailures = new List<(VoiceReference Voice, string Reason)>();
        BookLock? bookLock = null;
        PreviewAudition audition = Audition(
            dataRoot,
            provider,
            player,
            () => bookLock,
            failures.Add,
            (voice, reason) => synthesisFailures.Add((voice, reason)));

        // Record Aria while the book is unlocked, so the locked click below is a hit.
        await audition.PlayAsync(Aria);
        Assert.Single(provider.Requests);

        bookLock = BookLock.Unfinished;
        await audition.PlayAsync(Aria);

        Assert.Single(provider.Requests);
        Assert.Equal(2, player.OpenedPaths.Count);
        Assert.Empty(failures);

        // Ryan is not recorded: the locked miss is refused with the lock's own reason and never
        // synthesizes, so the cache stays exactly as it was.
        await audition.PlayAsync(Ryan);

        Assert.Single(provider.Requests);
        Assert.Equal(2, player.OpenedPaths.Count);
        Assert.Null(audition.Preparing);
        Assert.Equal(["Previews are paused while a conversion is unfinished."], failures);
        // A refusal is not a failed synthesis, so it never marks the voice.
        Assert.Empty(synthesisFailures);
    }

    private static string DataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static PreviewAudition Audition(
        string dataRoot,
        ITtsProvider provider,
        ScriptedPreviewPlayer player,
        Func<BookLock?>? bookLock = null,
        Action<string>? failed = null,
        Action<VoiceReference, string>? synthesisFailed = null)
    {
        var providers = new TtsProviderRegistry(provider);
        var priority = new PreviewWorkPriority();
        var audition = new PreviewAudition(
            new PreviewStore(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            bookLock ?? (() => null),
            _ => PackageRevision,
            priority,
            player,
            action => action());
        if (failed is not null)
            audition.Failed += failed;
        if (synthesisFailed is not null)
            audition.SynthesisFailed += synthesisFailed;
        return audition;
    }

    private static string EntryPath(string dataRoot, ITtsProvider provider, VoiceReference voice)
    {
        var cache = new PreviewCache(dataRoot);
        var store = new PreviewStore(cache, new TtsProviderRegistry(provider), CastingViewModel.PreviewSentence);
        PreviewVoice described = store.Describe(voice, PackageRevision);
        return cache.EntryPath(described.Key, described.Container);
    }

    private static TtsCatalogResult EmptyCatalog() =>
        new([], "fixture-catalog", DateTimeOffset.UnixEpoch);

    /// <summary>
    /// A provider whose synthesis waits for the test's release after a stop, then proves the
    /// cancellation source was not disposed while playback still owns the run.
    /// </summary>
    private sealed class StopProbeProvider : ITtsProvider
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public ObjectDisposedException? DisposedException { get; private set; }

        public bool ObservedCancellation { get; private set; }

        public void Release() => _release.TrySetResult();

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => EmptyCatalog();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            _entered.TrySetResult();
            _release.Task.GetAwaiter().GetResult();
            try
            {
                _ = cancellation.WaitHandle;
            }
            catch (ObjectDisposedException exception)
            {
                DisposedException = exception;
            }
            ObservedCancellation = cancellation.IsCancellationRequested;
            cancellation.ThrowIfCancellationRequested();
            throw new InvalidOperationException("A cancelled synthesis never returns a recording.");
        }
    }

    /// <summary>
    /// A provider whose synthesis holds the reply until the test releases it, so Preparing can be
    /// observed while the recording genuinely runs.
    /// </summary>
    private sealed class GatedProvider : ITtsProvider
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public List<TtsSynthesisRequest> Requests { get; } = [];

        public void Release() => _release.TrySetResult();

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => EmptyCatalog();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Requests.Add(request);
            _entered.TrySetResult();
            _release.Task.GetAwaiter().GetResult();
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, [1, 2, 3, 4]);
            return new TtsSynthesisResult(
                request.Voice, request.DestinationPath, ScriptedProviderDescriptions.Edge.NativeFormat, 0.1);
        }
    }
}
