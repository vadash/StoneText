using StoneText.App.Speech;

namespace StoneText.App.Previews;

/// <summary>
/// The one place that routes a preview voice to a custom reference pool. The audition draws
/// through it; voices without a pool, including Phonon custom voices, continue to synthesis.
/// </summary>
internal static class CustomPreview
{
    /// <summary>
    /// Resolves the voice's custom pool and draws one reference clip: true when the voice is
    /// custom, with the clip path set on success and the user-visible empty-pool reason set on
    /// a draw failure, matching the audition's failure line. False when the voice is not custom,
    /// with both outs left empty.
    /// </summary>
    public static bool TryHandleCustomVoice(
        TtsProviderRegistry providers,
        VoiceReference voice,
        out string path,
        out string reason)
    {
        path = "";
        reason = "";
        if (PoolFor(providers, voice) is not { } pool)
            return false;
        if (pool.TryDrawReferenceClip(voice, out string audioPath, out string _))
        {
            path = audioPath;
            return true;
        }
        reason = $"The voice pool for '{voice.VoiceId}' is unavailable: it has no readable reference clip.";
        return true;
    }

    /// <summary>The voice's custom pool when the voice is custom, else null.</summary>
    private static ICustomVoicePool? PoolFor(TtsProviderRegistry providers, VoiceReference voice) =>
        providers.Resolve(voice.Provider) is ICustomVoicePool pool && pool.IsCustomVoice(voice)
            ? pool
            : null;
}
