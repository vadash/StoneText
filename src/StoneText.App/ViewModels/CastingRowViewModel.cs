using StoneText.App.Edge;

namespace StoneText.App.ViewModels;

/// <summary>
/// One casting picker row: the normalized catalog voice with its accent label, availability with
/// a problem reason, the exclusive selection, and the per-row preview play command. The row
/// carries no casting policy; the owning view model decides the selection and preview rules.
/// </summary>
internal sealed class CastingRowViewModel(
    VoiceReference reference,
    string displayName,
    VoiceGender gender,
    VoiceAccent accent,
    bool isAvailable,
    string? problemReason,
    Action play,
    Func<bool> canPlay) : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;

    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The gender group this row belongs to; grouping is presentation only.</summary>
    public VoiceGender Gender { get; } = gender;

    public string DisplayName { get; } = displayName;

    public string AccentLabel => accent switch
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
    /// Selection moves only onto available voices. An unavailable voice refuses a new selection
    /// and resyncs the control to unchecked; a saved choice that is missing or unusable is
    /// retained selected through <see cref="RetainSelection"/>, never by user action.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            if (value && !IsAvailable)
            {
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
                return;
            }
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    /// <summary>Retention-only selection of a saved choice the catalog dropped or marked unusable.</summary>
    internal void RetainSelection() => _isSelected = true;

    public System.Windows.Input.ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One presentation group of casting rows; grouping never filters, gates, or reserves anything.</summary>
internal sealed class CastingGroupViewModel(string header, IReadOnlyList<CastingRowViewModel> rows)
{
    public string Header { get; } = header;

    public string HeaderAutomationId => $"CastingGroup:{Header}";

    public IReadOnlyList<CastingRowViewModel> Rows { get; } = rows;
}
