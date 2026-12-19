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
}
