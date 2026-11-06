namespace StoneText.App.Speech;

/// <summary>
/// The custom-voice pool draw seam: a uniform-random reference clip from the voice's own pool.
/// Slice 2 pattern-matches this seam off the provider registry to serve preview playback.
/// </summary>
public interface ICustomVoicePool
{
    /// <summary>
    /// Draws one uniform-random reference clip for the voice: the absolute clip audio path and
    /// its exact transcript. False when the pool is unavailable, empty, or unreadable.
    /// </summary>
    bool TryDrawReferenceClip(VoiceReference voice, out string audioPath, out string transcript);
}
