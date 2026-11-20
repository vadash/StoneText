using System.ComponentModel;
using System.Windows.Input;
using StoneText.App.Speech;
using StoneText.App.Voice;

namespace StoneText.App.ViewModels;

/// <summary>
/// One Voice review row: the flat clip index, its audio summary, and its editable transcript.
/// Keep and golden changes rebuild the row list, so this row is a snapshot the group template
/// binds; only the playing highlight mutates in place. Edits commit through the Voice command,
/// never through this row.
/// </summary>
internal sealed class VoiceClipRowViewModel : INotifyPropertyChanged
{
    private readonly VoiceClipRow _row;
    private bool _isPlaying;

    internal VoiceClipRowViewModel(VoiceClipRow row) => _row = row;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The flat row order across every visible group.</summary>
    public int Index => _row.Index;

    /// <summary>The group this row belongs to.</summary>
    public int GroupIndex => _row.GroupIndex;

    /// <summary>The clip start in seconds on the merged timeline.</summary>
    public double Start => _row.Start;

    /// <summary>The start as m:ss for the row label.</summary>
    public string StartLabel => $"{(int)(Start / 60)}:{(int)(Start % 60):D2}";

    /// <summary>The clip duration in seconds, joins included.</summary>
    public double Duration => _row.Duration;

    /// <summary>The duration as a whole-second label.</summary>
    public string DurationLabel => $"{Duration:0}s";

    /// <summary>The verbatim transcript; the TextBox commits edits through the Voice command.</summary>
    public string Transcript => _row.Transcript;

    /// <summary>Whether the row is kept.</summary>
    public bool IsKept => _row.IsKept;

    /// <summary>Whether the row holds its group's golden star.</summary>
    public bool IsGolden => _row.IsGolden;

    /// <summary>The ordered spans this clip assembles from, for the save handoff.</summary>
    public IReadOnlyList<VoicePiece> Pieces => _row.Clip.Pieces;

    /// <summary>Whether this row is the one currently playing, for the highlight.</summary>
    public bool IsPlaying
    {
        get => _isPlaying;
        internal set
        {
            if (_isPlaying == value)
                return;
            _isPlaying = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
        }
    }
}

/// <summary>
/// One speaker group's header and rows: Name defaults to the rank number, Gender, Accent, and
/// Note feed this group's Save, and its Save command is the only save entry on the screen. The
/// group keeps its header values when a keep or golden change rebuilds its rows.
/// </summary>
internal sealed class VoiceSpeakerGroupViewModel : INotifyPropertyChanged
{
    private readonly Func<VoiceSpeakerGroupViewModel, Task> _save;
    private List<VoiceClipRowViewModel> _rows = [];
    private string _name;
    private VoiceGender _gender = VoiceGender.Unknown;
    private VoiceAccent _accent = VoiceAccent.Unknown;
    private string _note = "";
    private bool _isSaving;

    internal VoiceSpeakerGroupViewModel(VoiceClipGroup group, Func<VoiceSpeakerGroupViewModel, Task> save)
    {
        Group = group;
        _save = save;
        _name = group.Number;
        SaveCommand = new RelayCommand(() => _ = _save(this), () => CanSave && !IsSaving);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal VoiceClipGroup Group { get; }

    /// <summary>The speaker's rank number, the default name and the header label.</summary>
    public string NumberLabel => Group.Number;

    /// <summary>The review rows in timeline order.</summary>
    public IReadOnlyList<VoiceClipRowViewModel> Rows => _rows;

    /// <summary>How many rows in this group are kept.</summary>
    public int KeptCount => Group.KeptCount;

    /// <summary>Whether this group holds its golden star.</summary>
    public bool HasGolden => Group.HasGolden;

    /// <summary>How many golden rows this group holds: one when starred, zero without.</summary>
    public int GoldenCount => Group.GoldenCount;

    /// <summary>The voice display name this group's Save writes into the package metadata.</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value)
                return;
            _name = value;
            Raise(nameof(Name));
            Raise(nameof(CanSave));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>The voice metadata gender this group's Save writes.</summary>
    public VoiceGender Gender
    {
        get => _gender;
        set
        {
            if (_gender == value)
                return;
            _gender = value;
            Raise(nameof(Gender));
        }
    }

    /// <summary>The voice metadata accent this group's Save writes.</summary>
    public VoiceAccent Accent
    {
        get => _accent;
        set
        {
            if (_accent == value)
                return;
            _accent = value;
            Raise(nameof(Accent));
        }
    }

    /// <summary>The voice note this group's Save writes.</summary>
    public string Note
    {
        get => _note;
        set
        {
            if (_note == value)
                return;
            _note = value;
            Raise(nameof(Note));
        }
    }

    /// <summary>Whether this group's Save enables: two kept rows, its golden, and a name.</summary>
    public bool CanSave => Group.KeptCount >= 2 && Group.HasGolden && !string.IsNullOrWhiteSpace(_name);

    /// <summary>Whether this group's save run is active.</summary>
    public bool IsSaving
    {
        get => _isSaving;
        internal set
        {
            if (_isSaving == value)
                return;
            _isSaving = value;
            Raise(nameof(IsSaving));
            Raise(nameof(CanSave));
        }
    }

    /// <summary>Saves this group's kept clips as one voice package.</summary>
    public ICommand SaveCommand { get; }

    internal void SetRows(List<VoiceClipRowViewModel> rows)
    {
        _rows = rows;
        Raise(nameof(Rows));
        Refresh();
    }

    internal void Refresh()
    {
        Raise(nameof(KeptCount));
        Raise(nameof(HasGolden));
        Raise(nameof(GoldenCount));
        Raise(nameof(CanSave));
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
