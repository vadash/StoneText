using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The audition and warm-up over a custom voice pool: a custom preview plays a drawn reference
/// clip as-is with no synthesis and no cache entry, even under the book lock, while an empty
/// pool raises the voice with its reason beside the failure line and the warm-up skips custom
/// rows because reference playback needs no recording.
/// </summary>
public sealed class PreviewCustomReferenceTests
{
    private static readonly VoiceReference Custom = new("custom", "my-voice");

    private static readonly VoiceReference Designed = new("custom", "designed-voice");

    private const string PackageRevision = "pkg-1";

    [Fact]
    public async Task A_custom_preview_plays_the_drawn_clip_with_no_synthesis_and_no_cache_entry()
    {
        string dataRoot = DataRoot("custom-preview-play");
        string clip = ClipFile(dataRoot);
        var provider = new PoolProvider(_ => (true, clip));
        var player = new ScriptedPreviewPlayer();
        int stateChanges = 0;
        PreviewAudition audition = Audition(dataRoot, provider, player);
        audition.StateChanged += () => stateChanges++;

        await audition.PlayAsync(Custom);

        Assert.Equal([clip], player.OpenedPaths);
        Assert.Equal(0, provider.SynthesizeCalls);
        Assert.False(Directory.Exists(Path.Combine(dataRoot, "previews")));
        Assert.Equal(Custom, audition.Playing);
        Assert.Null(audition.Preparing);
        Assert.True(stateChanges > 0);
    }

    [Fact]
    public async Task A_second_custom_click_draws_again_with_no_cache_involvement()
    {
        string dataRoot = DataRoot("custom-preview-twice");
        string clip = ClipFile(dataRoot);
        var provider = new PoolProvider(_ => (true, clip));
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);

        await audition.PlayAsync(Custom);
        await audition.PlayAsync(Custom);

        Assert.Equal([clip, clip], player.OpenedPaths);
        Assert.Equal(0, provider.SynthesizeCalls);
        Assert.False(Directory.Exists(Path.Combine(dataRoot, "previews")));
        Assert.Equal(Custom, audition.Playing);
    }

    [Fact]
    public async Task Under_the_lock_a_custom_preview_still_plays()
    {
        string dataRoot = DataRoot("custom-preview-lock");
        string clip = ClipFile(dataRoot);
        var provider = new PoolProvider(_ => (true, clip));
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        var synthesisFailures = new List<(VoiceReference Voice, string Reason)>();
        PreviewAudition audition = Audition(
            dataRoot,
            provider,
            player,
            () => BookLock.InFlight,
            failures.Add,
            (voice, reason) => synthesisFailures.Add((voice, reason)));

        await audition.PlayAsync(Custom);

        Assert.Equal([clip], player.OpenedPaths);
        Assert.Equal(Custom, audition.Playing);
        Assert.Empty(failures);
        Assert.Empty(synthesisFailures);
        Assert.Equal(0, provider.SynthesizeCalls);
    }

    [Fact]
    public async Task An_empty_pool_raises_the_voice_and_names_it_while_playing_nothing()
    {
        string dataRoot = DataRoot("custom-preview-empty");
        var provider = new PoolProvider(_ => (false, ""));
        var player = new ScriptedPreviewPlayer();
        var failures = new List<string>();
        var synthesisFailures = new List<(VoiceReference Voice, string Reason)>();
        PreviewAudition audition = Audition(
            dataRoot,
            provider,
            player,
            failed: failures.Add,
            synthesisFailed: (voice, reason) => synthesisFailures.Add((voice, reason)));

        await audition.PlayAsync(Custom);

        Assert.Empty(player.OpenedPaths);
        Assert.Null(audition.Playing);
        Assert.Null(audition.Preparing);
        (VoiceReference Voice, string Reason) raised = Assert.Single(synthesisFailures);
        Assert.Equal(Custom, raised.Voice);
        string line = Assert.Single(failures);
        Assert.Contains(Custom.VoiceId, line, StringComparison.Ordinal);
        Assert.Contains(raised.Reason, line, StringComparison.Ordinal);
    }

    [Fact]
    public void The_helper_reports_the_empty_pool_reason_verbatim()
    {
        var provider = new PoolProvider(_ => (false, ""));
        var providers = new TtsProviderRegistry(provider);
        bool custom = CustomPreview.TryHandleCustomVoice(providers, Custom, out string path, out string reason);
        Assert.True(custom);
        Assert.Empty(path);
        Assert.Equal($"The voice pool for '{Custom.VoiceId}' is unavailable: it has no readable reference clip.", reason);
    }

    [Fact]
    public async Task A_designed_voice_on_a_pool_provider_still_synthesizes_into_the_cache()
    {
        string dataRoot = DataRoot("designed-preview-synth");
        string clip = ClipFile(dataRoot);
        var provider = new DesignedPoolProvider(clip);
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);

        await audition.PlayAsync(Designed);

        string entry = EntryPath(dataRoot, provider, Designed);
        Assert.Equal(1, provider.SynthesizeCalls);
        Assert.Equal([entry], player.OpenedPaths);
        Assert.True(File.Exists(entry));
        Assert.Equal(Designed, audition.Playing);
        Assert.Null(audition.Preparing);
    }

    [Fact]
    public async Task Warmup_records_a_designed_row_on_a_pool_provider()
    {
        string dataRoot = DataRoot("designed-warmup-record");
        var provider = new DesignedPoolProvider(Path.Combine(dataRoot, "clip.wav"));
        TtsProviderRegistry providers = new(provider);
        var warmup = new PreviewWarmup(
            new PreviewStore(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            new PreviewWorkPriority(),
            () => false,
            _ => Task.CompletedTask,
            action => action());

        warmup.Start(
            new TtsCatalogResult(
                [new VoiceCatalogRecord(
                    Designed,
                    BuiltIn: true,
                    Designed.VoiceId,
                    Description: null,
                    VoiceGender.Unknown,
                    VoiceAccent.Us,
                    SourceRevision: "fixture-catalog-1",
                    Available: true,
                    ProblemReason: null)],
                "fixture-catalog-1",
                DateTimeOffset.UnixEpoch),
            ["custom"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["custom"] = PackageRevision },
            new AccentSelection(Us: true, Uk: true, Other: false),
            []);
        await warmup.WaitForIdleAsync();

        Assert.True(warmup.Total > 0);
        Assert.Equal(1, provider.SynthesizeCalls);
        Assert.True(File.Exists(EntryPath(dataRoot, provider, Designed)));
    }

    [Fact]
    public async Task Warmup_skips_custom_rows_without_synthesizing()
    {
        string dataRoot = DataRoot("custom-warmup-skip");
        var provider = new PoolProvider(_ => (false, ""));
        TtsProviderRegistry providers = new(provider);
        var warmup = new PreviewWarmup(
            new PreviewStore(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            new PreviewWorkPriority(),
            () => false,
            _ => Task.CompletedTask,
            action => action());

        warmup.Start(
            new TtsCatalogResult(
                [new VoiceCatalogRecord(
                    Custom,
                    BuiltIn: false,
                    Custom.VoiceId,
                    Description: null,
                    VoiceGender.Unknown,
                    VoiceAccent.Us,
                    SourceRevision: "fixture-catalog-1",
                    Available: true,
                    ProblemReason: null)],
                "fixture-catalog-1",
                DateTimeOffset.UnixEpoch),
            ["custom"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["custom"] = PackageRevision },
            new AccentSelection(Us: true, Uk: true, Other: false),
            []);
        await warmup.WaitForIdleAsync();

        Assert.Equal(0, warmup.Total);
        Assert.Equal(0, provider.SynthesizeCalls);
        Assert.False(Directory.Exists(Path.Combine(dataRoot, "previews")));
    }

    private static string DataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string ClipFile(string dataRoot)
    {
        string clip = Path.Combine(dataRoot, "clip.wav");
        File.WriteAllBytes(clip, [1, 2, 3, 4]);
        return clip;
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
        var audition = new PreviewAudition(
            new PreviewStore(new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            bookLock ?? (() => null),
            _ => PackageRevision,
            new PreviewWorkPriority(),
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

    /// <summary>
    /// A custom pool provider whose synthesis throws, so any recording attempt fails the test
    /// instead of hiding behind a written file.
    /// </summary>
    private sealed class PoolProvider(Func<VoiceReference, (bool Ok, string Path)> draw) : ITtsProvider, ICustomVoicePool
    {
        public int SynthesizeCalls;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Local("custom");

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            new([], "fixture-catalog", DateTimeOffset.UnixEpoch);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Interlocked.Increment(ref SynthesizeCalls);
            throw new InvalidOperationException("A custom preview never synthesizes.");
        }

        public bool IsCustomVoice(VoiceReference voice) => voice == Custom;

        public bool TryDrawReferenceClip(VoiceReference voice, out string audioPath, out string transcript)
        {
            (bool ok, string path) = draw(voice);
            audioPath = ok ? path : "";
            transcript = "";
            return ok;
        }
    }

    private sealed class DesignedPoolProvider(string clip) : ITtsProvider, ICustomVoicePool
    {
        public int SynthesizeCalls;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Local("custom");

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            new([], "fixture-catalog", DateTimeOffset.UnixEpoch);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Interlocked.Increment(ref SynthesizeCalls);
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, [1, 2, 3, 4]);
            return new TtsSynthesisResult(
                request.Voice, request.DestinationPath, ScriptedProviderDescriptions.Local("custom").NativeFormat, 0.1);
        }

        public bool IsCustomVoice(VoiceReference voice) => voice == Custom;

        public bool TryDrawReferenceClip(VoiceReference voice, out string audioPath, out string transcript)
        {
            audioPath = clip;
            transcript = "";
            return true;
        }
    }
}
