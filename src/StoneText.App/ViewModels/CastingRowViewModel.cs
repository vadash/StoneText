using System.ComponentModel;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One voice picker row for the active role: the normalized catalog voice with its accent,
/// availability with a problem reason, and the presentation-only grouping key. The row mirrors
/// the workflow's reserved-voice rule for the active role — a voice another role chose is
/// crossed out and unselectable here, while the role's own current choice stays selectable —
/// and carries no casting policy. Selection is the view's single ListBox selection, surfaced as
/// <see cref="CastingViewModel.SelectedRow"/>.
/// </summary>
internal sealed class CastingRowViewModel(
    VoiceReference reference,
    string displayName,
    VoiceGender gender,
    VoiceAccent accent,
    bool isAvailable,
    string? problemReason,
    string? groupHeaderOverride,
    Action play,
    Func<bool> canPlay) : INotifyPropertyChanged
{
    private bool _isReservedByOther;
    private bool _isCurrentChoice;

    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The voice's gender; grouping is presentation only.</summary>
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

    /// <summary>Whether the active role may take this voice: available and not reserved by another role.</summary>
    public bool IsSelectable => IsAvailable && !IsReservedByOther;

    /// <summary>True when a role other than the active one holds this voice; the row reads crossed out and its select control is disabled.</summary>
    public bool IsReservedByOther
    {
        get => _isReservedByOther;
        set
        {
            if (_isReservedByOther == value) return;
            _isReservedByOther = value;
            RaiseChanged(nameof(IsReservedByOther));
            RaiseChanged(nameof(IsSelectable));
        }
    }

    /// <summary>True when the active role's current voice assignment is this voice.</summary>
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
    /// The presentation group this row belongs to; the view's CollectionViewSource groups on
    /// this key. The retained saved-choice row overrides its gender group so it stays in its
    /// own "Saved choice" group instead of "Unknown gender".
    /// </summary>
    public string GroupHeader => groupHeaderOverride ?? Gender switch
    {
        VoiceGender.Male => "Male voices",
        VoiceGender.Female => "Female voices",
        _ => "Unknown gender",
    };

    public System.Windows.Input.ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
