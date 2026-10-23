using System.Windows.Media;

namespace StoneText.App.ViewModels;

/// <summary>
/// The playback seam the casting preview drives: open, play, and close one native media file.
/// The production binding wraps System.Windows.Media.MediaPlayer; the workflow-seam tests bind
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

/// <summary>The production preview player: the finalized native MP3 plays directly through MediaPlayer.</summary>
internal sealed class MediaPlayerPreviewPlayer : IPreviewPlayer
{
    private readonly MediaPlayer _player = new();

    public MediaPlayerPreviewPlayer()
    {
        _player.MediaFailed += (_, failure) => OpenFailed?.Invoke(failure.ErrorException.Message);
    }

    public event Action<string>? OpenFailed;

    public void Open(string path) => _player.Open(new Uri(path));

    public void Play() => _player.Play();

    public void Close() => _player.Close();
}
