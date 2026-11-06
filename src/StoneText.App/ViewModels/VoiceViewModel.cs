namespace StoneText.App.ViewModels;

/// <summary>
/// The Voice screen: the unnumbered helper screen beside Settings. It holds one chapter audio
/// file path from a drop or the browse command and carries its own in-window failure line, so
/// ingress never touches the live book or its lock state.
/// </summary>
internal sealed class VoiceViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly string[] AudioExtensions = [".mp3", ".wav", ".m4a", ".ogg", ".flac"];

    /// <summary>
    /// The audio allow-list as the one picker filter the view hands to the OS dialog, so the
    /// test and the dialog read the same words instead of two copies of them.
    /// </summary>
    public static string AudioFileFilter { get; } =
        "Chapter audio (*.mp3;*.wav;*.m4a;*.ogg;*.flac)|*.mp3;*.wav;*.m4a;*.ogg;*.flac|All files (*.*)|*.*";

    private string? _voiceSourcePath;
    private string _voiceFailureText = "";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The held chapter audio path, or null before any accepted file.</summary>
    public string? VoiceSourcePath
    {
        get => _voiceSourcePath;
        private set
        {
            if (_voiceSourcePath == value) return;
            _voiceSourcePath = value;
            Raise(nameof(VoiceSourcePath));
            Raise(nameof(VoiceSourceName));
            Raise(nameof(HasVoiceSource));
        }
    }

    /// <summary>The held file's name, empty while nothing is held.</summary>
    public string VoiceSourceName => _voiceSourcePath is null ? "" : Path.GetFileName(_voiceSourcePath);

    /// <summary>Whether a voice source file is held.</summary>
    public bool HasVoiceSource => _voiceSourcePath is not null;

    /// <summary>
    /// The Voice screen's one non-modal failure line. Empty means no line; every refusal names
    /// the audio allow-list.
    /// </summary>
    public string VoiceFailureText
    {
        get => _voiceFailureText;
        private set
        {
            if (_voiceFailureText == value) return;
            _voiceFailureText = value;
            Raise(nameof(VoiceFailureText));
            Raise(nameof(HasVoiceFailure));
        }
    }

    /// <summary>Whether the Voice failure line shows.</summary>
    public bool HasVoiceFailure => _voiceFailureText.Length > 0;

    /// <summary>Raised with the same message the Voice line shows.</summary>
    public event Action<string>? FailureRecorded;

    /// <summary>
    /// The one Voice ingress gate, shared by the drop and the browse command. An accepted file
    /// is held by path and any earlier line clears; a refusal names the allow-list on the Voice
    /// line and keeps the held file.
    /// </summary>
    internal static string? RefusalFor(IReadOnlyList<string> paths) =>
        paths.Count != 1 || !IsAudio(paths[0]) ? Refusal : null;

    internal void Accept(string path)
    {
        VoiceFailureText = "";
        VoiceSourcePath = path;
    }

    internal void Refuse(string message)
    {
        VoiceFailureText = message;
        FailureRecorded?.Invoke(message);
    }

    private static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string Refusal =>
        "Drop one chapter audio file (mp3, wav, m4a, ogg, flac); other files cannot build a voice.";

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
}
