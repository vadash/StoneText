using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// One rail entry: the screen it opens, the marker and title it shows, and its one short state
/// phrase. The shell owns the values, so the view binds them and copies no rail text.
/// </summary>
internal sealed class RailEntryViewModel : INotifyPropertyChanged
{
    private string _statePhrase = "";
    private bool _isActive;
    private bool _isLockVisible;

    internal RailEntryViewModel(
        AppScreen screen,
        string title,
        string marker,
        string automationId,
        ICommand showCommand)
    {
        Screen = screen;
        Title = title;
        Marker = marker;
        AutomationId = automationId;
        ShowCommand = showCommand;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The screen the entry opens.</summary>
    public AppScreen Screen { get; }

    /// <summary>The rail name, for example Book or Carry-over.</summary>
    public string Title { get; }

    /// <summary>The step number, or Optional for the unnumbered Carry-over entry.</summary>
    public string Marker { get; }

    /// <summary>The entry button's automation id, which the desktop smoke flows find.</summary>
    public string AutomationId { get; }

    /// <summary>The state phrase's automation id, derived so the pair never drifts.</summary>
    public string StatusAutomationId => AutomationId + "Status";

    /// <summary>The Locked mark's automation id, derived so the pair never drifts.</summary>
    public string LockAutomationId => AutomationId + "Lock";

    /// <summary>The command that moves the shell to this entry's screen.</summary>
    public ICommand ShowCommand { get; }

    /// <summary>
    /// The one short state phrase under the title: a count, a completion word, or a gate. Live
    /// progress belongs to the Activity dock and never appears here.
    /// </summary>
    public string StatePhrase
    {
        get => _statePhrase;
        set
        {
            if (_statePhrase == value)
                return;
            _statePhrase = value;
            Raise(nameof(StatePhrase));
        }
    }

    /// <summary>True while the shell shows this entry's screen, so the rail tints it.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
                return;
            _isActive = value;
            Raise(nameof(IsActive));
        }
    }

    /// <summary>True while the book lock holds and this entry is a locked one.</summary>
    public bool IsLockVisible
    {
        get => _isLockVisible;
        set
        {
            if (_isLockVisible == value)
                return;
            _isLockVisible = value;
            Raise(nameof(IsLockVisible));
        }
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

internal sealed partial class MainWindowViewModel
{
    /// <summary>
    /// The rail's five entries in display order: the four numbered screens with the optional
    /// Carry-over between Review and Casting.
    /// </summary>
    public IReadOnlyList<RailEntryViewModel> RailEntries { get; }

    /// <summary>The Book page's step label, derived from the rail's own numbering.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string BookStepText => StepTextFor(AppScreen.Book);

    /// <summary>The Review page's step label, derived from the rail's own numbering.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string ReviewStepText => StepTextFor(AppScreen.Review);

    /// <summary>The Carry-over page's label, which names the entry optional instead of a step.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string CarryOverStepText => StepTextFor(AppScreen.CarryOver);

    /// <summary>The Casting page's step label, derived from the rail's own numbering.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string CastingStepText => StepTextFor(AppScreen.Casting);

    /// <summary>The Conversion page's step label, derived from the rail's own numbering.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string ConversionStepText => StepTextFor(AppScreen.Conversion);

    /// <summary>
    /// The page label for one screen. The number comes from the rail's single numbering source,
    /// so the step count cannot disagree with the entries.
    /// </summary>
    private static string StepTextFor(AppScreen screen) =>
        StepNumberOf(screen) is int step ? $"Step {step} of 4" : "Optional";

    /// <summary>
    /// The rail marker for one screen: its step number, or Optional when the screen carries no
    /// number in the rail. Settings and Voice carry none either, and they sit below the divider.
    /// </summary>
    private static string MarkerFor(AppScreen screen) =>
        StepNumberOf(screen)?.ToString(CultureInfo.InvariantCulture) ?? "Optional";

    /// <summary>The numbered screens in rail order; every unnumbered screen returns null.</summary>
    private static int? StepNumberOf(AppScreen screen) => screen switch
    {
        AppScreen.Book => 1,
        AppScreen.Review => 2,
        AppScreen.Casting => 3,
        AppScreen.Conversion => 4,
        _ => null,
    };

    /// <summary>
    /// Publishes every entry's active mark, state phrase, and lock mark from the shell's facts.
    /// The entry values are pushed because a list of fixed entries outlives the snapshot.
    /// </summary>
    private void SyncRail()
    {
        bool bookLocked = HasBookLock;
        foreach (RailEntryViewModel entry in RailEntries)
        {
            entry.IsActive = entry.Screen == ActiveScreen;
            entry.StatePhrase = entry.Screen switch
            {
                AppScreen.Book => BookScreenStatus,
                AppScreen.Review => ReviewScreenStatus,
                AppScreen.CarryOver => CarryOverScreenStatus,
                AppScreen.Casting => CastingScreenStatus,
                AppScreen.Conversion => ConversionScreenStatus,
                _ => throw new InvalidOperationException(
                    $"No rail state phrase is defined for {entry.Screen}."),
            };
            entry.IsLockVisible = bookLocked
                && entry.Screen is AppScreen.Book or AppScreen.Review or AppScreen.Casting;
        }
    }
}
