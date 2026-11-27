using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Voice;

namespace StoneText.App.ViewModels;

/// <summary>One saved-voice row for the list: provider identity, display metadata, counts, damage.
/// TitleText and SecondLineText serve both providers: OmniVoice keeps the display name and clip
/// counts, a Phonon row shows provider plus display name and its raw accent code plus gender.</summary>
internal sealed class SavedVoiceSummaryViewModel
{
    internal SavedVoiceSummaryViewModel(VoicePackageSummary summary)
    {
        VoiceId = summary.VoiceId;
        FolderPath = summary.FolderPath;
        DisplayName = summary.DisplayName;
        Gender = summary.Gender;
        Accent = summary.Accent;
        Note = summary.Note;
        TotalClips = summary.TotalClips;
        UsableClips = summary.UsableClips;
        ProblemReason = summary.ProblemReason;
        Provider = summary.Provider;
        CatalogVoiceId = summary.CatalogVoiceId ?? summary.VoiceId;
        AccentCode = summary.AccentCode;
    }

    public string VoiceId { get; }

    public string FolderPath { get; }

    public string DisplayName { get; }

    public VoiceGender Gender { get; }

    public VoiceAccent Accent { get; }

    public string Note { get; }

    public int TotalClips { get; }

    public int UsableClips { get; }

    public string? ProblemReason { get; }

    public string Provider { get; }

    public string CatalogVoiceId { get; }

    public string? AccentCode { get; }

    public bool HasProblem => !string.IsNullOrWhiteSpace(ProblemReason);

    public string CountsText => $"{UsableClips} of {TotalClips} clips usable";

    public string TitleText =>
        IsPhonon ? $"{VoiceDisplay.ProviderLabel(Provider)} — {DisplayName}" : DisplayName;

    public string SecondLineText =>
        IsPhonon ? $"{AccentCode ?? AccentWord(Accent)} · {GenderWord}" : CountsText;

    private bool IsPhonon => Provider == Phonon.PhononProvider.ProviderId;

    private string GenderWord => Gender switch
    {
        VoiceGender.Female => "female",
        VoiceGender.Male => "male",
        _ => "unknown",
    };

    private static string AccentWord(VoiceAccent accent) => accent switch
    {
        VoiceAccent.Us => "US",
        VoiceAccent.Uk => "UK",
        _ => "??",
    };
}

/// <summary>One staged saved-voice clip over a load baseline: stem, WAV duration, transcript, problem.</summary>
internal sealed class SavedVoiceClipViewModel : INotifyPropertyChanged
{
    private readonly VoicePackageClipEdit _edit;
    private readonly Action _notifyEdited;
    private readonly Func<SavedVoiceClipViewModel, bool> _canRemove;
    private bool _isPlaying;

    internal SavedVoiceClipViewModel(
        VoicePackageClipEdit edit,
        Action notifyEdited,
        Func<SavedVoiceClipViewModel, bool> canRemove)
    {
        _edit = edit;
        _notifyEdited = notifyEdited;
        _canRemove = canRemove;
        RemoveCommand = new RelayCommand(_ => ToggleRemove(), _ => CanRemove);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Stem => _edit.Stem;

    public string? WavPath => _edit.WavPath;

    public string Transcript
    {
        get => _edit.Transcript;
        set
        {
            if (_edit.Transcript == value)
                return;
            _edit.Transcript = value;
            Raise(nameof(Transcript));
            _notifyEdited();
        }
    }

    public double? DurationSeconds => _edit.DurationSeconds;

    public string DurationText => _edit.DurationSeconds is { } seconds
        ? $"{seconds:0.0} s"
        : "unreadable";

    public string? ProblemReason => _edit.ProblemReason;

    public bool HasProblem => !string.IsNullOrWhiteSpace(_edit.ProblemReason);

    public bool IsRemoved
    {
        get => _edit.IsRemoved;
        private set
        {
            if (_edit.IsRemoved == value)
                return;
            _edit.IsRemoved = value;
            Raise(nameof(IsRemoved));
            Raise(nameof(RemoveLabel));
            Raise(nameof(CanPlay));
            _notifyEdited();
        }
    }

    public string RemoveLabel => IsRemoved ? "Undo" : "Remove";

    public bool CanPlay => !IsRemoved && _edit.WavPath is not null && _edit.DurationSeconds is > 0;

    public bool CanRemove => _canRemove(this);

    public bool IsPlaying
    {
        get => _isPlaying;
        internal set
        {
            if (_isPlaying == value)
                return;
            _isPlaying = value;
            Raise(nameof(IsPlaying));
        }
    }

    public ICommand RemoveCommand { get; }

    internal VoicePackageClipEdit Edit => _edit;

    internal void RefreshRemoveGate()
    {
        Raise(nameof(CanRemove));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void ToggleRemove()
    {
        if (!CanRemove)
            return;
        IsRemoved = !IsRemoved;
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>One staged saved-voice detail over a load baseline: mutable fields plus ordered clip rows.
/// A Phonon detail has no clip rows; its edits are name, gender, the raw accent code, and the note.</summary>
internal sealed class SavedVoiceViewModel : INotifyPropertyChanged
{
    private VoicePackageEdit _edit;
    private string _cleanName;
    private VoiceGender _cleanGender;
    private VoiceAccent _cleanAccent;
    private string _cleanNote;
    private string? _cleanAccentCode;
    private readonly Dictionary<SavedVoiceClipViewModel, (string Transcript, bool IsRemoved)> _cleanClips = new();
    private readonly Action _notifyEdited;

    internal SavedVoiceViewModel(VoicePackageEdit edit, Action notifyEdited)
    {
        _edit = edit;
        _notifyEdited = notifyEdited;
        _cleanName = edit.Name;
        _cleanGender = edit.Gender;
        _cleanAccent = edit.Accent;
        _cleanNote = edit.Note;
        _cleanAccentCode = edit.AccentCode;
        Clips = new ObservableCollection<SavedVoiceClipViewModel>();
        RebuildClips();
        SnapshotClips();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string VoiceId => _edit.VoiceId;

    public string FolderPath => _edit.FolderPath;

    public string Provider => _edit.Provider;

    public string CatalogVoiceId => _edit.CatalogVoiceId ?? _edit.VoiceId;

    public bool IsPhonon => Provider == Phonon.PhononProvider.ProviderId;

    public bool IsOmniVoice => !IsPhonon;

    public string Name
    {
        get => _edit.Name;
        set
        {
            if (_edit.Name == value)
                return;
            _edit.Name = value;
            Raise(nameof(Name));
            _notifyEdited();
        }
    }

    public VoiceGender Gender
    {
        get => _edit.Gender;
        set
        {
            if (_edit.Gender == value)
                return;
            _edit.Gender = value;
            Raise(nameof(Gender));
            _notifyEdited();
        }
    }

    public VoiceAccent Accent
    {
        get => _edit.Accent;
        set
        {
            if (_edit.Accent == value)
                return;
            _edit.Accent = value;
            Raise(nameof(Accent));
            _notifyEdited();
        }
    }

    public string Note
    {
        get => _edit.Note;
        set
        {
            if (_edit.Note == value)
                return;
            _edit.Note = value;
            Raise(nameof(Note));
            _notifyEdited();
        }
    }

    /// <summary>The raw two-letter accent code a Phonon voice carries. Typed text normalizes to
    /// uppercase; empty clears the accent. OmniVoice details never bind it.</summary>
    public string AccentCodeText
    {
        get => _edit.AccentCode ?? "";
        set
        {
            string normalized = value.Trim().ToUpperInvariant();
            if (string.Equals(_edit.AccentCode ?? "", normalized, StringComparison.Ordinal))
                return;
            _edit.AccentCode = normalized.Length == 0 ? null : normalized;
            Raise(nameof(AccentCodeText));
            _notifyEdited();
        }
    }

    public ObservableCollection<SavedVoiceClipViewModel> Clips { get; }

    public bool IsDirty =>
        !string.Equals(_edit.Name, _cleanName, StringComparison.Ordinal)
        || _edit.Gender != _cleanGender
        || _edit.Accent != _cleanAccent
        || !string.Equals(_edit.Note, _cleanNote, StringComparison.Ordinal)
        || !string.Equals(_edit.AccentCode ?? "", _cleanAccentCode ?? "", StringComparison.Ordinal)
        || Clips.Any(clip => !_cleanClips.TryGetValue(clip, out var clean)
            || !string.Equals(clip.Transcript, clean.Transcript, StringComparison.Ordinal)
            || clip.IsRemoved != clean.IsRemoved);

    public int TotalClips => Clips.Count;

    public int UsableClips => Clips.Count(IsUsableNow);

    public string? DamageText
    {
        get
        {
            string damage = string.Join(" ", Clips
                .Where(clip => !clip.IsRemoved && clip.HasProblem)
                .Select(clip => clip.ProblemReason));
            return damage.Length == 0 ? null : damage;
        }
    }

    internal VoicePackageEdit Edit => _edit;

    internal void MarkClean()
    {
        _cleanName = _edit.Name;
        _cleanGender = _edit.Gender;
        _cleanAccent = _edit.Accent;
        _cleanNote = _edit.Note;
        _cleanAccentCode = _edit.AccentCode;
        SnapshotClips();
        Raise(nameof(IsDirty));
    }

    internal void Reload(VoicePackageEdit fresh)
    {
        _edit = fresh;
        _cleanName = fresh.Name;
        _cleanGender = fresh.Gender;
        _cleanAccent = fresh.Accent;
        _cleanNote = fresh.Note;
        _cleanAccentCode = fresh.AccentCode;
        RebuildClips();
        SnapshotClips();
        Raise(nameof(VoiceId));
        Raise(nameof(FolderPath));
        Raise(nameof(Name));
        Raise(nameof(Gender));
        Raise(nameof(Accent));
        Raise(nameof(Note));
        Raise(nameof(AccentCodeText));
        Raise(nameof(TotalClips));
        Raise(nameof(UsableClips));
        Raise(nameof(DamageText));
        Raise(nameof(IsDirty));
    }

    internal void NotifyClipEdited()
    {
        foreach (SavedVoiceClipViewModel clip in Clips)
            clip.RefreshRemoveGate();
        Raise(nameof(IsDirty));
        Raise(nameof(TotalClips));
        Raise(nameof(UsableClips));
        Raise(nameof(DamageText));
        _notifyEdited();
    }

    internal bool CanRemoveClip(SavedVoiceClipViewModel clip)
    {
        if (clip.IsRemoved)
            return true;
        if (!IsUsableNow(clip))
            return true;
        return Clips.Any(other => other != clip && IsUsableNow(other));
    }

    private static bool IsUsableNow(SavedVoiceClipViewModel clip) =>
        !clip.IsRemoved
        && clip.WavPath is not null
        && clip.DurationSeconds is > 0
        && !string.IsNullOrWhiteSpace(clip.Transcript);

    private void RebuildClips()
    {
        Clips.Clear();
        foreach (VoicePackageClipEdit edit in _edit.Clips)
            Clips.Add(new SavedVoiceClipViewModel(edit, NotifyClipEdited, CanRemoveClip));
    }

    private void SnapshotClips()
    {
        _cleanClips.Clear();
        foreach (SavedVoiceClipViewModel clip in Clips)
            _cleanClips[clip] = (clip.Transcript, clip.IsRemoved);
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
