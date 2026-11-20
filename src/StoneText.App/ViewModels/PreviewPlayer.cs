namespace StoneText.App.ViewModels;

/// <summary>One source span a preview plays, in source seconds.</summary>
internal readonly record struct PreviewSpan(double Start, double Duration);

/// <summary>
/// The playback seam the casting preview drives: open, play, and close one preview. The
/// production binding is <see cref="Audio.WaveOutPreviewPlayer"/>; the workflow-seam tests bind
/// a stub. This is test-seam design, not product abstraction. A clip open carries its audio
/// windows, so a review row plays its exact spans instead of the whole source.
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

    /// <summary>
    /// Raised on a background thread when the requested playback reaches its end. A close or a
    /// replacement open cancels the playback and raises nothing.
    /// </summary>
    event Action? PlaybackFinished;

    void Open(string path);

    /// <summary>
    /// Opens the source for one clip window: playback starts at <paramref name="startSeconds"/>
    /// and runs <paramref name="durationSeconds"/>. A zero window plays the whole source, which
    /// keeps the casting preview path unchanged.
    /// </summary>
    void Open(string path, double startSeconds, double durationSeconds);

    /// <summary>
    /// Opens the source for an ordered span list: the spans play in order with exactly 300 ms of
    /// digital silence between neighbours, and each span's quiet edges are trimmed at the -40 dBFS
    /// peak threshold the saved clips use. An empty list plays the whole source.
    /// </summary>
    void Open(string path, IReadOnlyList<PreviewSpan> spans);

    void Play();

    /// <summary>Stops playback and releases the file, so the caller can delete it afterwards.</summary>
    void Close();
}
