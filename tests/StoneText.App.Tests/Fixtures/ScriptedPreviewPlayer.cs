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

    public void Open(string path) => OpenedPaths.Add(path);

    public void Open(string path, double startSeconds, double durationSeconds) => OpenedPaths.Add(path);

    public void Play()
    {
    }

    public void Close() => CloseCount++;

    /// <summary>Reports that the given entry failed to decode, as the real player would on its background thread.</summary>
    public void RaiseDecodeFailed(string path, string message) => DecodeFailed?.Invoke(path, message);

    /// <summary>Reports a playback failure, as the real player would on its background thread.</summary>
    public void RaiseOpenFailed(string message) => OpenFailed?.Invoke(message);
}
