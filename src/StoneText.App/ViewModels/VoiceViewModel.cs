using System.Windows.Input;
using StoneText.App.Stt;
using StoneText.App.Voice;

namespace StoneText.App.ViewModels;

/// <summary>One transcript commit: the row index and the verbatim text the row holds.</summary>
internal sealed record VoiceTranscriptEdit(int Index, string Text);

/// <summary>
/// The Voice screen: the unnumbered helper screen beside Settings. It holds one chapter audio
/// file path from a drop or the browse command and carries its own in-window failure line, so
/// ingress never touches the live book or its lock state. Accepting a source transcribes its
/// words and publishes the sliced review rows; row commands delegate to that review state.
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

    private Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>> _transcribe;
    private Func<IReadOnlyList<SttProtocol.SttWord>, IReadOnlyList<ReferenceClip>> _slice;
    private readonly IPreviewPlayer _player;
    private readonly VoiceClipReview _review = new();
    private readonly List<VoiceClipRowViewModel> _clipRows = [];
    private readonly CancellationTokenSource _disposal = new();

    private string? _voiceSourcePath;
    private string _voiceFailureText = "";
    private string _voiceStageText = "";
    private bool _isTranscribing;
    private int _generation;

    public VoiceViewModel(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>> transcribe,
        Func<IReadOnlyList<SttProtocol.SttWord>, IReadOnlyList<ReferenceClip>> slice,
        IPreviewPlayer player)
    {
        _transcribe = transcribe;
        _slice = slice;
        _player = player;
        ToggleVoiceKeepCommand = new RelayCommand(
            parameter => ToggleKeep(RowIndex(parameter)),
            _ => _clipRows.Count > 0);
        SetVoiceGoldenCommand = new RelayCommand(
            parameter => SetGolden(RowIndex(parameter)),
            parameter => ValidRow(RowIndex(parameter)));
        PlayVoiceClipCommand = new RelayCommand(
            parameter => PlayRow(RowIndex(parameter)),
            parameter => ValidRow(RowIndex(parameter)) && HasVoiceSource);
        CommitVoiceTranscriptCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is VoiceTranscriptEdit edit)
                    CommitTranscript(edit.Index, edit.Text);
            },
            parameter => parameter is VoiceTranscriptEdit edit && ValidRow(edit.Index));
    }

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

    /// <summary>The live transcription stage; empty while idle.</summary>
    public string VoiceStageText
    {
        get => _voiceStageText;
        private set
        {
            if (_voiceStageText == value) return;
            _voiceStageText = value;
            Raise(nameof(VoiceStageText));
            Raise(nameof(HasVoiceStage));
        }
    }

    /// <summary>Whether a transcription run is in flight.</summary>
    public bool HasVoiceStage => _voiceStageText.Length > 0;

    /// <summary>Whether a transcription run is in flight.</summary>
    public bool IsTranscribing
    {
        get => _isTranscribing;
        private set
        {
            if (_isTranscribing == value) return;
            _isTranscribing = value;
            Raise(nameof(IsTranscribing));
        }
    }

    /// <summary>The chronological review rows; empty before the first transcription lands.</summary>
    public IReadOnlyList<VoiceClipRowViewModel> ClipRows => _clipRows;

    /// <summary>How many review rows are kept.</summary>
    public int KeptCount => _review.KeptCount;

    /// <summary>Whether exactly one golden row holds the star.</summary>
    public bool HasGolden => _review.HasGolden;

    /// <summary>Toggles the row's Keep box; the star follows the review rule.</summary>
    public ICommand ToggleVoiceKeepCommand { get; }

    /// <summary>Moves the one golden star to the row and keeps it.</summary>
    public ICommand SetVoiceGoldenCommand { get; }

    /// <summary>Plays the row's exact audio span from the held source.</summary>
    public ICommand PlayVoiceClipCommand { get; }

    /// <summary>Commits the row's transcript verbatim; it never re-runs transcription.</summary>
    public ICommand CommitVoiceTranscriptCommand { get; }

    /// <summary>Overrides the transcription run; tests script words without a worker process.</summary>
    internal Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>> Transcribe
    {
        set => _transcribe = value;
    }

    /// <summary>Overrides the word slicer; tests stage fixed clips without wording words.</summary>
    internal Func<IReadOnlyList<SttProtocol.SttWord>, IReadOnlyList<ReferenceClip>> Slice
    {
        set => _slice = value;
    }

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

    /// <summary>
    /// Holds the accepted source and runs its transcription to completion: the stage line tracks
    /// the run, and the sliced words replace the review rows. Every transcription or slicing
    /// failure lands on the Voice line with zero rows; cancelling the window abandons the run.
    /// </summary>
    internal async Task AcceptForReviewAsync(string path)
    {
        Accept(path);
        ClearRows();
        int generation = ++_generation;
        IsTranscribing = true;
        VoiceStageText = "Transcribing chapter audio.";
        try
        {
            // The await captures the caller's context, so rows and lines publish where the
            // accept started, the way the import path publishes its rows.
            IReadOnlyList<SttProtocol.SttWord> words = await _transcribe(path, _disposal.Token).ConfigureAwait(true);
            if (generation != _generation)
                return;
            VoiceStageText = "Slicing clips.";
            IReadOnlyList<ReferenceClip> clips = _slice(words);
            if (generation != _generation)
                return;
            if (clips.Count == 0)
            {
                Fail("The transcription held no usable clips; nothing to review.");
                return;
            }
            _review.SetClips(clips);
            PublishRows();
            VoiceStageText = "";
        }
        catch (OperationCanceledException)
        {
            VoiceStageText = "";
        }
        catch (Exception failure)
        {
            if (generation == _generation)
                Fail($"Voice transcription failed: {failure.Message}");
        }
        finally
        {
            if (generation == _generation)
                IsTranscribing = false;
        }
    }

    internal void Refuse(string message)
    {
        VoiceFailureText = message;
        FailureRecorded?.Invoke(message);
    }

    internal void CancelTranscription() => _disposal.Cancel();

    private void ToggleKeep(int index)
    {
        if (!ValidRow(index))
            return;
        _review.SetKeep(index, !_review.Rows[index].IsKept);
        PublishRows();
    }

    private void SetGolden(int index)
    {
        if (!ValidRow(index))
            return;
        _review.SetGolden(index);
        PublishRows();
    }

    private void CommitTranscript(int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ValidRow(index))
            return;
        _review.EditTranscript(index, text);
        PublishRows();
    }

    private void PlayRow(int index)
    {
        if (!ValidRow(index) || VoiceSourcePath is null)
            return;
        VoiceClipRow row = _review.Rows[index];
        try
        {
            _player.Open(VoiceSourcePath, row.Start, row.Duration);
            _player.Play();
        }
        catch (Exception failure)
        {
            Fail($"Voice preview failed: {failure.Message}");
        }
    }

    private void PublishRows()
    {
        _clipRows.Clear();
        foreach (VoiceClipRow row in _review.Rows)
            _clipRows.Add(new VoiceClipRowViewModel(row));
        Raise(nameof(ClipRows));
        Raise(nameof(KeptCount));
        Raise(nameof(HasGolden));
    }

    private void ClearRows()
    {
        _review.SetClips([]);
        _clipRows.Clear();
        Raise(nameof(ClipRows));
        Raise(nameof(KeptCount));
        Raise(nameof(HasGolden));
    }

    private void Fail(string message)
    {
        ClearRows();
        VoiceStageText = "";
        Refuse(message);
    }

    private bool ValidRow(int index) => index >= 0 && index < _review.Rows.Count;

    private static int RowIndex(object? parameter) => parameter is int index ? index : -1;

    private static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string Refusal =>
        "Drop one chapter audio file (mp3, wav, m4a, ogg, flac); other files cannot build a voice.";

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
}
