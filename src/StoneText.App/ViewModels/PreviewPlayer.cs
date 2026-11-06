namespace StoneText.App.ViewModels;

/// <summary>
/// The playback seam the casting preview drives: open, play, and close one preview. The
/// production binding is <see cref="Audio.WaveOutPreviewPlayer"/>; the workflow-seam tests bind
/// a stub. This is test-seam design, not product abstraction. A clip open carries its audio
/// window, so a review row plays its exact span instead of the whole source.
/// </summary>
internal interface IPreviewPlayer
{
    /// <summary>Raised when the player reports a playback failure; the message is user-visible text.</summary>
    event Action<string>? OpenFailed;

    /// <summary>
    /// Raised when an entry the player was asked to open cannot be decoded: the path is the one it
    /// was given and the message is user-visible text. The caller deletes the entry, because a
    /// corrupt recording repairs itself on the next click, and reports the failure.
    /// </summary>
    event Action<string, string>? DecodeFailed;

    void Open(string path);

    /// <summary>
    /// Opens the source for one clip window: playback starts at <paramref name="startSeconds"/>
    /// and runs <paramref name="durationSeconds"/>. A zero window plays the whole source, which
    /// keeps the casting preview path unchanged.
    /// </summary>
    void Open(string path, double startSeconds, double durationSeconds);

    void Play();

    /// <summary>Stops playback and releases the file, so the caller can delete it afterwards.</summary>
    void Close();
}
