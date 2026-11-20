using StoneText.App.ViewModels;

namespace StoneText.App.Tests.Fixtures;

/// <summary>The playback seam double that records opens and closes and never touches media.</summary>
internal sealed class ScriptedPreviewPlayer : IPreviewPlayer
{
    public List<string> OpenedPaths { get; } = [];

    public int CloseCount { get; private set; }

    /// <summary>
    /// The playback-failure seam, kept so a test can drive the caller's failure path with the exact
    /// message the real player would report from its background thread.
    /// </summary>
    public event Action<string>? OpenFailed;

    /// <summary>
    /// The decode-failure seam, kept so a test can drive the caller's eviction path with the exact
    /// path and message the real player would report.
    /// </summary>
    public event Action<string, string>? DecodeFailed;

    /// <summary>Raised when a test drives the playback end its caller clears the highlight on.</summary>
    public event Action? PlaybackFinished;

    public void Open(string path) => OpenedPaths.Add(path);

    public void Open(string path, double startSeconds, double durationSeconds) => OpenedPaths.Add(path);

    public void Open(string path, IReadOnlyList<PreviewSpan> spans) => OpenedPaths.Add(path);

    public void Play()
    {
    }

    /// <summary>Reports that the preview reached its end, as the real player would on its background thread.</summary>
    internal void RaisePlaybackFinished() => PlaybackFinished?.Invoke();

    public void Close() => CloseCount++;

    /// <summary>Reports that the given entry failed to decode, as the real player would on its background thread.</summary>
    public void RaiseDecodeFailed(string path, string message) => DecodeFailed?.Invoke(path, message);

    /// <summary>Reports a playback failure, as the real player would on its background thread.</summary>
    public void RaiseOpenFailed(string message) => OpenFailed?.Invoke(message);
}
