using StoneText.App.ViewModels;

namespace StoneText.App.Tests.Fixtures;

/// <summary>The playback seam double that records opens and closes and never touches media.</summary>
internal sealed class ScriptedPreviewPlayer : IPreviewPlayer
{
    public List<string> OpenedPaths { get; } = [];

    public int CloseCount { get; private set; }

    // Playback never fails in this double, so the event keeps no subscribers.
    public event Action<string>? OpenFailed
    {
        add { }
        remove { }
    }

    public void Open(string path) => OpenedPaths.Add(path);

    public void Play()
    {
    }

    public void Close() => CloseCount++;
}
