using System.ComponentModel;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One voice row of the picker: the normalized catalog voice with its accent, availability with
/// a problem reason, and the strike state the view reads. Availability is a catalog display fact
/// about whether the voice still exists. Whether the voice may go to the active role is not the
/// row's decision: <see cref="RefusalReason"/> carries the shared assignability answer, so a row
/// cannot look assignable and then revert after the click. The row carries no casting policy; it
/// mirrors one cast snapshot.
/// </summary>
internal sealed class CastingRowViewModel(
    VoiceReference reference,
    string displayName,
    VoiceGender gender,
    VoiceAccent accent,
    bool isAvailable,
    string? problemReason,
    Action play,
    Func<bool> canPlay,
    Action select,
    Func<bool> canSelect) : INotifyPropertyChanged
{
    private bool _isHeldByOther;
    private string? _refusalReason;
    private bool _isCurrentChoice;
    private bool _isPreparing;
    private bool _isPlaying;

    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The voice's gender; the column it appears in is the one thing it decides.</summary>
    public VoiceGender Gender { get; } = gender;

    /// <summary>The normalized accent; the picker's accent filter reads this, never names or descriptions.</summary>
    public VoiceAccent Accent { get; } = accent;

    public string DisplayName { get; } = displayName;

    public string AccentLabel => Accent switch
    {
        VoiceAccent.Us => "US accent",
        VoiceAccent.Uk => "UK accent",
        _ => "unknown accent",
    };

    /// <summary>Stable per-row UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"CastingRow:{VoiceId}";

    public bool IsAvailable { get; } = isAvailable;

    public string ProblemText => problemReason ?? "";

    /// <summary>
    /// Whether the assignment target may take this voice: the catalog still carries it and the
    /// shared assignability answer has no refusal for it. A voice an ordinary role holds stays
    /// selectable, because selecting it takes the voice from that role.
    /// </summary>
    public bool IsSelectable => IsAvailable && RefusalReason is null;

    /// <summary>
    /// True when any other role holds this voice, whatever the provenance of that hold; the row
    /// reads crossed out and selecting it moves the voice.
    /// </summary>
    public bool IsHeldByOther
    {
        get => _isHeldByOther;
        set
        {
            if (_isHeldByOther == value) return;
            _isHeldByOther = value;
            RaiseChanged(nameof(IsHeldByOther));
        }
    }

    /// <summary>
    /// The shared assignability answer's user-visible reason this voice may not go to the active
    /// role, or null when it may. The row holds no policy of its own: the value is the same answer
    /// the assignment guard throws, which is why the row is selectable exactly when it is null.
    /// </summary>
    public string? RefusalReason
    {
        get => _refusalReason;
        set
        {
            if (_refusalReason == value) return;
            _refusalReason = value;
            RaiseChanged(nameof(RefusalReason));
            RaiseChanged(nameof(IsSelectable));
        }
    }

    /// <summary>True when the assignment target's current voice assignment is this voice.</summary>
    public bool IsCurrentChoice
    {
        get => _isCurrentChoice;
        set
        {
            if (_isCurrentChoice == value) return;
            _isCurrentChoice = value;
            RaiseChanged(nameof(IsCurrentChoice));
        }
    }

    /// <summary>
    /// True while this voice's preview is being synthesized, so the row shows Preparing and its
    /// play control is disabled until the recording lands or the preview is stopped.
    /// </summary>
    public bool IsPreparing
    {
        get => _isPreparing;
        set
        {
            if (_isPreparing == value) return;
            _isPreparing = value;
            RaiseChanged(nameof(IsPreparing));
        }
    }

    /// <summary>True while this voice's cached recording is playing, so the row's play control offers Stop.</summary>
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            RaiseChanged(nameof(IsPlaying));
        }
    }

    public System.Windows.Input.ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    /// <summary>Takes this voice for the assignment target, which moves it from any ordinary holder.</summary>
    public System.Windows.Input.ICommand SelectCommand { get; } = new RelayCommand(() => select(), canSelect);

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
