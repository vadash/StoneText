using System.ComponentModel;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One voice row of the picker: the normalized catalog voice with its accent, availability with
/// a problem reason, and the strike state the view reads. A voice another role holds reads
/// crossed out, but only a voice a fallback row holds is refused: taking an ordinary role's
/// voice is how the user moves a voice from one role to another, while a fallback voice belongs
/// to its reservation. The row carries no casting policy; it mirrors one cast snapshot.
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
    private bool _isFallbackVoiceOfOther;
    private bool _isCurrentChoice;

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
    /// Whether the assignment target may take this voice: available, and not a voice a fallback
    /// row holds. A voice an ordinary role holds stays selectable, because selecting it takes the
    /// voice from that role.
    /// </summary>
    public bool IsSelectable => IsAvailable && !IsFallbackVoiceOfOther;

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

    /// <summary>True when a fallback row holds this voice, which makes the reservation refuse the take.</summary>
    public bool IsFallbackVoiceOfOther
    {
        get => _isFallbackVoiceOfOther;
        set
        {
            if (_isFallbackVoiceOfOther == value) return;
            _isFallbackVoiceOfOther = value;
            RaiseChanged(nameof(IsFallbackVoiceOfOther));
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

    public System.Windows.Input.ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    /// <summary>Takes this voice for the assignment target, which moves it from any ordinary holder.</summary>
    public System.Windows.Input.ICommand SelectCommand { get; } = new RelayCommand(() => select(), canSelect);

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
