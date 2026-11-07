using StoneText.App.Conversion;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

public sealed partial class PreviewProcessedTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private const string PackageRevision = "pkg-1";

    [Fact]
    public async Task Processed_preview_plays_uncached_and_deletes_the_temporary_on_stop()
    {
        string dataRoot = DataRoot("processed-uncached");
        var provider = new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog", DateTimeOffset.UnixEpoch),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);
        string? seenChain = null;

        await audition.PlayProcessedAsync(Aria, ChainOn(), (source, chain) =>
        {
            seenChain = chain;
            return source;
        }, CancellationToken.None);

        Assert.Equal(Aria, audition.Playing);
        string played = Assert.Single(player.OpenedPaths);
        Assert.True(File.Exists(played));
        Assert.DoesNotContain(".opus", played, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(seenChain);
        Assert.DoesNotContain("silenceremove=stop_silence=0.6", seenChain, StringComparison.Ordinal);
        Assert.Contains("silenceremove", seenChain, StringComparison.Ordinal);
        var store = new PreviewStore(
            new PreviewCache(dataRoot), new TtsProviderRegistry(provider), CastingViewModel.PreviewSentence);
        Assert.False(store.TryHit(store.Describe(Aria, PackageRevision), out _));

        audition.Stop();

        Assert.False(File.Exists(played));
        Assert.Null(audition.Playing);
    }

    [Fact]
    public async Task Chain_off_preview_plays_the_raw_recording_with_no_processing_call()
    {
        string dataRoot = DataRoot("processed-chain-off");
        var provider = new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog", DateTimeOffset.UnixEpoch),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = Audition(dataRoot, provider, player);
        bool processed = false;

        await audition.PlayProcessedAsync(Aria, ChainOff(), (source, _) =>
        {
            processed = true;
            return source;
        }, CancellationToken.None);

        Assert.False(processed);
        Assert.Equal(Aria, audition.Playing);
        Assert.True(File.Exists(Assert.Single(player.OpenedPaths)));
    }

    [Fact]
    public async Task Locked_processed_preview_is_refused_with_the_lock_reason_and_synthesizes_nothing()
    {
        string dataRoot = DataRoot("processed-locked");
        var provider = new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog", DateTimeOffset.UnixEpoch),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var player = new ScriptedPreviewPlayer();
        BookLock? bookLock = null;
        var failures = new List<string>();
        PreviewAudition audition = Audition(dataRoot, provider, player, () => bookLock);
        audition.Failed += failures.Add;

        await audition.PlayProcessedAsync(Aria, ChainOn(), (source, chain) => source, CancellationToken.None);
        Assert.Equal(Aria, audition.Playing);
        string played = Assert.Single(player.OpenedPaths);
        Assert.Empty(failures);

        bookLock = BookLock.Unfinished;
        bool processed = false;
        int files = Directory.GetFiles(dataRoot, "*", SearchOption.AllDirectories).Length;
        await audition.PlayProcessedAsync(Aria, ChainOn(), (source, chain) =>
        {
            processed = true;
            return source;
        }, CancellationToken.None);

        Assert.Equal(["Previews are paused while a conversion is unfinished."], failures);
        Assert.Single(provider.Requests);
        Assert.False(processed);
        Assert.Equal([played], player.OpenedPaths);
        Assert.Equal(1, player.CloseCount);
        Assert.Equal(Aria, audition.Playing);
        Assert.Equal(files, Directory.GetFiles(dataRoot, "*", SearchOption.AllDirectories).Length);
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
        Func<BookLock?>? bookLock = null)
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
        return audition;
    }

    private static OutputPolicy ChainOn() => OutputPolicy.Create(48000, 7, 200, 600);

    private static OutputPolicy ChainOff() => ChainOn() with
    {
        EqualizerEnabled = false,
        DeEsserEnabled = false,
        CompressorEnabled = false,
        SilenceRemovalEnabled = false,
        NormalizeEnabled = false,
        FadeInEnabled = false,
    };
}
