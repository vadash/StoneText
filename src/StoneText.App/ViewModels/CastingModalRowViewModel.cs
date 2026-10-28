using System.ComponentModel;

namespace StoneText.App.ViewModels;

/// <summary>
/// One character row of the assignment modal: the role's current voice, its provider, and its
/// readiness problem, plus the action that makes this character the picker's target. The row owns
/// no state of its own; it forwards the role row it wraps, so an assignment made while the modal
/// is open reads correctly without rebuilding the modal's list.
/// </summary>
internal sealed class CastingModalRowViewModel : INotifyPropertyChanged
{
    private readonly Action<CastingModalRowViewModel> _assign;

    public CastingModalRowViewModel(
        CastRoleRowViewModel row,
        Action<CastingModalRowViewModel> assign,
        Func<bool> canAssign)
    {
        Row = row;
        _assign = assign;
        AssignCommand = new RelayCommand(() => _assign(this), canAssign);
        Row.PropertyChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AssignmentText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProviderText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProblemText)));
        };
    }

    /// <summary>The character's role row, which carries the role and its mirrored state.</summary>
    public CastRoleRowViewModel Row { get; }

    public string CharacterId => Row.Role.CharacterId ?? "";

    public string DisplayName => Row.DisplayName;

    public string AssignmentText => Row.AssignmentText;

    /// <summary>The provider id of the current voice, empty while the character holds none.</summary>
    public string ProviderText => Row.ProviderText;

    public string ProblemText => Row.ProblemText;

    /// <summary>Stable per-character UIA identity, so automation and assistive tools address one modal row exactly.</summary>
    public string AutomationId => $"CastingModalRow:{CharacterId}";

    public System.Windows.Input.ICommand AssignCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;
}
