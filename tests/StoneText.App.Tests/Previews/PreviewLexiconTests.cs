using StoneText.App.Persistence;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The preview store threads the active pronunciation lexicon and provider id into the speech
/// text the provider receives.
/// </summary>
public sealed class PreviewLexiconTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    [Fact]
    public void A_preview_request_uses_the_global_lexicon_for_the_voice_provider()
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("preview-lexicon"), "data");
        Directory.CreateDirectory(dataRoot);
        File.WriteAllText(
            PronunciationLexicon.GlobalPath(dataRoot),
            """
            [
              { "pattern": "lazy dog", "replacement": "lazy canine" },
              { "pattern": "quick", "replacement": "fast", "provider": "phonon" }
            ]
            """);
        var provider = new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog", DateTimeOffset.UnixEpoch),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var store = new PreviewStore(
            new PreviewCache(dataRoot),
            new TtsProviderRegistry(provider),
            CastingViewModel.PreviewSentence,
            () => PronunciationLexicon.Load(dataRoot));
        PreviewVoice voice = store.Describe(Aria, "pkg-1");

        store.Synthesize(voice, CancellationToken.None);

        TtsSynthesisRequest request = Assert.Single(provider.Requests);
        Assert.Equal("The quick brown fox jumps over the lazy canine.", request.Text);
    }

    [Fact]
    public void Editing_the_lexicon_invalidates_the_cached_preview_and_synthesizes_again()
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("preview-lexicon-invalidation"), "data");
        Directory.CreateDirectory(dataRoot);
        string path = PronunciationLexicon.GlobalPath(dataRoot);
        File.WriteAllText(path, """[{ "pattern": "quick", "replacement": "fast" }]""");
        var provider = new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog", DateTimeOffset.UnixEpoch),
            ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));
        var store = new PreviewStore(
            new PreviewCache(dataRoot),
            new TtsProviderRegistry(provider),
            CastingViewModel.PreviewSentence,
            () => PronunciationLexicon.Load(dataRoot));

        PreviewVoice first = store.Describe(Aria, "pkg-1");
        Assert.False(store.TryHit(first, out _));
        string firstPath = store.Synthesize(first, CancellationToken.None);
        File.WriteAllText(path, """[{ "pattern": "quick", "replacement": "swift" }]""");

        PreviewVoice second = store.Describe(Aria, "pkg-1");

        Assert.False(store.TryHit(second, out _));
        string secondPath = store.Synthesize(second, CancellationToken.None);
        Assert.NotEqual(firstPath, secondPath);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal("The fast brown fox jumps over the lazy dog.", provider.Requests[0].Text);
        Assert.Equal("The swift brown fox jumps over the lazy dog.", provider.Requests[1].Text);
    }
}
