namespace StoneText.App.ViewModels;

/// <summary>
/// The playback seam the casting preview drives: open, play, and close one preview. The
/// production binding is <see cref="Audio.WaveOutPreviewPlayer"/>; the workflow-seam tests bind
/// a stub. This is test-seam design, not product abstraction.
/// </summary>
internal interface IPreviewPlayer
{
    /// <summary>Raised when the player reports a playback failure; the message is user-visible text.</summary>
    event Action<string>? OpenFailed;

    void Open(string path);

    void Play();

    /// <summary>Stops playback and releases the file, so the caller can delete it afterwards.</summary>
    void Close();
}
