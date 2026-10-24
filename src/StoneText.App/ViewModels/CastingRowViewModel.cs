using StoneText.App.Edge;

namespace StoneText.App.ViewModels;

/// <summary>
/// One casting picker row: the normalized catalog voice with its accent label, availability with
/// a problem reason, the presentation-only grouping key, and the per-row preview play command.
/// Selection is the view's single ListBox selection, surfaced as
/// <see cref="CastingViewModel.SelectedRow"/>; the row carries no selection state and no casting
/// policy.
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
    Func<bool> canPlay)
{
    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The voice's gender; grouping is presentation only.</summary>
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
}
