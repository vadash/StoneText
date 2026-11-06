namespace StoneText.App.Speech;

/// <summary>
/// The custom-voice pool draw seam: a uniform-random reference clip from the voice's own pool.
/// </summary>
public interface ICustomVoicePool
{
    /// <summary>
    /// True when the custom voice area holds a folder for the voice id, even when the pool inside is unreadable.
    /// </summary>
    bool IsCustomVoice(VoiceReference voice);

    /// <summary>
    /// Draws one uniform-random reference clip for the voice: the absolute clip audio path and
    /// its exact transcript. False when the pool is unavailable, empty, or unreadable.
    /// </summary>
    bool TryDrawReferenceClip(VoiceReference voice, out string audioPath, out string transcript);
}
