using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Text;

namespace StoneText.App.Previews;

/// <summary>
/// One voice resolved for preview: the provider-qualified voice, the cache key its recording is
/// filed under, and the container its provider writes. Every field comes from the registry's
/// captured description and the caller's catalog revision, so two clicks on the same voice in the
/// same catalog, runtime, and device state name the same entry.
/// </summary>
internal sealed record PreviewVoice(VoiceReference Voice, PreviewCacheKey Key, string Container);

/// <summary>
/// A preview voice whose provider is not wired, so it cannot be recorded. The casting screen
/// treats the voice as unavailable: it neither records the sentence nor reports a failure.
/// </summary>
internal sealed class PreviewUnavailableException(string message) : Exception(message);

/// <summary>
/// The preview cache's one facade over the provider registry: it resolves a voice into the entry
/// identity the cache files it under, reports a hit, and synthesizes a miss into a temporary file
/// in the provider's own folder. The recording is always the same fixed sentence, so nothing here
/// is book text and nothing depends on an imported book.
/// </summary>
internal sealed class PreviewStore(
    PreviewCache cache,
    TtsProviderRegistry providers,
    string sentence,
    Func<PronunciationLexicon>? lexiconSource = null)
{
    private const string UnreadableLexiconSha256 = "unreadable";

    private PronunciationLexicon ActiveLexicon() =>
        lexiconSource?.Invoke() ?? PronunciationLexicon.Empty;
    /// <summary>
    /// The preview identity of one voice, or <see cref="PreviewUnavailableException"/> when the
    /// registry holds no usable description of its provider. The key carries the provider's
    /// runtime revision and device mode, so a runtime upgrade or a device switch misses rather
    /// than playing a recording the current worker would not produce.
    /// </summary>
    public PreviewVoice Describe(VoiceReference voice, string packageRevision)
    {
        TtsProviderDescription description = providers.Description(voice.Provider)
            ?? throw new PreviewUnavailableException($"No provider is wired for '{voice.Provider}'.");
        if (!description.Available)
        {
            throw new PreviewUnavailableException(
                description.AvailabilityReason ?? $"The provider '{voice.Provider}' cannot run.");
        }
        string lexiconSha256;
        try
        {
            lexiconSha256 = ActiveLexicon().ContentSha256;
        }
        catch (BootstrapFailedException)
        {
            lexiconSha256 = UnreadableLexiconSha256;
        }
        return new PreviewVoice(
            voice,
            new PreviewCacheKey(
                voice.Provider,
                voice.VoiceId,
                packageRevision,
                description.RuntimeRevision,
                description.Device ?? "",
                sentence,
                lexiconSha256),
            description.NativeFormat.Container);
    }

    /// <summary>The committed entry for this voice, when the cache holds one; a temporary file is never a hit.</summary>
    public bool TryHit(PreviewVoice voice, out string path) =>
        cache.TryGet(voice.Key, voice.Container, out path);

    /// <summary>
    /// Records one miss: the provider writes into a fresh temporary file in its own provider
    /// folder, and only a completed recording is renamed into place as the entry. A cancellation
    /// is checked before the rename, so a stopped preview never commits; the temporary is deleted
    /// whatever happens, and a provider failure propagates to the caller.
    /// </summary>
    public string Synthesize(PreviewVoice voice, CancellationToken cancellation)
    {
        ITtsProvider provider = providers.Resolve(voice.Voice.Provider)
            ?? throw new PreviewUnavailableException($"No provider is wired for '{voice.Voice.Provider}'.");
        Directory.CreateDirectory(cache.ProviderDirectory(voice.Key.ProviderId));
        string temporary = cache.NewTemporaryPath(voice.Key, voice.Container);
        try
        {
            PronunciationLexicon active = ActiveLexicon();
            if (!string.Equals(active.ContentSha256, voice.Key.LexiconSha256, StringComparison.Ordinal))
            {
                throw new BootstrapFailedException(
                    "The pronunciation lexicon changed while the preview was being recorded; try again.");
            }
            provider.Synthesize(
                new TtsSynthesisRequest(
                    voice.Voice,
                    SpeechText.ForProvider(sentence, voice.Voice.Provider, active),
                    temporary),
                TtsSynthesisSettings.Default,
                cancellation);
            cancellation.ThrowIfCancellationRequested();
            cache.Commit(voice.Key, voice.Container, temporary);
            return cache.EntryPath(voice.Key, voice.Container);
        }
        finally
        {
            AtomicFile.DeleteQuietly(temporary);
        }
    }

    /// <summary>
    /// Removes an entry that failed to decode, so the next click is a miss that records it again.
    /// Only a path inside the previews root is deleted.
    /// </summary>
    public void Evict(string path) => cache.Evict(path);

    /// <summary>
    /// Records the fixed sentence and runs it through the current chain with the chunk gap
    /// forced to zero, into a temporary file outside the cache. Nothing is committed, so the
    /// entry never becomes a hit. A chain-off policy plays the raw recording untouched.
    /// </summary>
    public string SynthesizeProcessed(
        PreviewVoice voice, StoneText.App.Conversion.OutputPolicy policy, Func<string, string, string> process)
    {
        ITtsProvider provider = providers.Resolve(voice.Voice.Provider)
            ?? throw new PreviewUnavailableException($"No provider is wired for '{voice.Voice.Provider}'.");
        Directory.CreateDirectory(cache.ProviderDirectory(voice.Key.ProviderId));
        string temporary = cache.NewTemporaryPath(voice.Key, voice.Container);
        try
        {
            PronunciationLexicon active = ActiveLexicon();
            provider.Synthesize(
                new TtsSynthesisRequest(
                    voice.Voice,
                    SpeechText.ForProvider(sentence, voice.Voice.Provider, active),
                    temporary),
                TtsSynthesisSettings.Default,
                CancellationToken.None);
            string chain = StoneText.App.Conversion.AudioChainFilter.Build(policy, 0);
            if (chain.Length == 0)
                return temporary;
            return process(temporary, chain);
        }
        catch
        {
            AtomicFile.DeleteQuietly(temporary);
            throw;
        }
    }
}
