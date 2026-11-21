using System.Windows.Input;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// Which screen the one window shows: the four numbered screens (Book, Review, Casting,
/// Conversion), the optional Carry-over, Settings, Help, and Voice.
/// </summary>
internal enum AppScreen
{
    Book,
    Review,
    CarryOver,
    Casting,
    Conversion,
    Settings,
    Help,
    Voice,
}

/// <summary>
/// The window's shell: the active screen, each screen's own rail status line, and the lock mark
/// the rail shows. The Activity dock owns failures and live state, so the shell never restates
/// them on a second surface.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>The screen the rail has active; moved only through <see cref="ShowScreen"/>.</summary>
    public AppScreen ActiveScreen { get; private set; }

    public bool IsBookActive => ActiveScreen == AppScreen.Book;

    public bool IsReviewActive => ActiveScreen == AppScreen.Review;

    public bool IsCarryOverActive => ActiveScreen == AppScreen.CarryOver;

    public bool IsCastingActive => ActiveScreen == AppScreen.Casting;

    public bool IsConversionActive => ActiveScreen == AppScreen.Conversion;

    public bool IsSettingsActive => ActiveScreen == AppScreen.Settings;

    public bool IsHelpActive => ActiveScreen == AppScreen.Help;

    public bool IsVoiceActive => ActiveScreen == AppScreen.Voice;

    /// <summary>
    /// The Book screen's count line: the chapters included out of the live book's total, or its
    /// empty state when the book holds none. It is the same fact the rail status names, from the
    /// same reading.
    /// </summary>
    public string ChapterCountText => CountTextFor(_workflow.ReadSnapshot());

    /// <summary>
    /// The Book line under its rail name: the count line, or that no book is open.
    /// </summary>
    public string BookScreenStatus
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return book.Chapters.Count == 0 ? "No book imported" : CountTextFor(book);
        }
    }

    /// <summary>
    /// The one wording of the chapter count: included out of total from one snapshot, and the
    /// empty state when the book holds no chapter. The count line and the rail status both read
    /// this, so the two surfaces can never disagree about the fact.
    /// </summary>
    private static string CountTextFor(BookSnapshot book)
    {
        IReadOnlyList<ChapterInclusion> chapters = book.Chapters;
        if (chapters.Count == 0)
            return "No chapters";
        return $"{chapters.Count(chapter => chapter.Included)} of {chapters.Count} chapters included";
    }

    /// <summary>The Review line under its rail name: the review rows the analysis published.</summary>
    public string ReviewScreenStatus =>
        ReviewRows.Count == 0 ? "No characters" : $"{ReviewRows.Count} characters";

    /// <summary>The Casting line under its rail name: the workflow's readiness gate as a word.</summary>
    public string CastingScreenStatus => Casting.IsReady ? "Ready" : "Not ready";

    /// <summary>
    /// The Conversion entry's completion state, not the live stage: the Activity dock owns the
    /// stage name, so every running phase reads In progress here.
    /// </summary>
    public string ConversionScreenStatus => _workflow.ReadSnapshot().Conversion.Phase switch
    {
        ConversionPhase.Idle => "Not started",
        ConversionPhase.Synthesizing => "In progress",
        ConversionPhase.Exporting => "In progress",
        ConversionPhase.Finalizing => "In progress",
        ConversionPhase.Finalized => "Finalized",
        ConversionPhase.Cleaning => "In progress",
        ConversionPhase.CleanupPending => "Cleanup pending",
        ConversionPhase.Completed => "Complete",
        ConversionPhase.Failed => "Failed",
        ConversionPhase.Cancelled => "Cancelled",
        _ => throw new InvalidOperationException(
            $"No rail status is defined for {_workflow.ReadSnapshot().Conversion.Phase}."),
    };

    /// <summary>Whether a book is imported; the Book screen's empty state is its inverse.</summary>
    public bool HasBook => _workflow.ReadSnapshot().HasImport;

    /// <summary>Whether the rail marks Book, Review, and Casting with the lock.</summary>
    public bool HasBookLock => _workflow.ReadSnapshot().IsBookLocked;

    /// <summary>The one reason line the rail shows while the lock holds.</summary>
    public string BookLockReason => ConversionLockedText;

    public ICommand ShowBookCommand { get; }

    public ICommand ShowReviewCommand { get; }

    /// <summary>
    /// The Review screen's one primary action and the member the page binds, not a second
    /// navigation path. It continues to Casting, has no carry-over-source gate, and never points
    /// at the optional Carry-over (ADR-0078).
    /// </summary>
    public ICommand ReviewPrimaryCommand => ShowCastingCommand;

    /// <summary>Moves to Carry-over; enabled exactly while a carry-over source is attached.</summary>
    public ICommand ShowCarryOverCommand { get; }

    public ICommand ShowCastingCommand { get; }

    public ICommand ShowConversionCommand { get; }

    public ICommand ShowSettingsCommand { get; }

    public ICommand ShowHelpCommand { get; }

    public ICommand ShowVoiceCommand { get; }

    /// <summary>Whether the window paints the dark palette; the rail toggle flips it.</summary>
    public bool IsDarkTheme { get; private set; }

    /// <summary>The toggle's label, naming the theme one click selects.</summary>
    public string ThemeToggleText => IsDarkTheme ? "Light" : "Dark";

    /// <summary>The toggle's accessible name, naming the mode one click selects.</summary>
    public string ThemeToggleName => IsDarkTheme ? "Switch to light mode" : "Switch to dark mode";

    /// <summary>
    /// Flips the theme and hands the new value to the view's apply callback once. The command has
    /// no enablement gate, so the theme stays reachable while the Book lock holds.
    /// </summary>
    public ICommand ToggleThemeCommand { get; }

    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        Raise(nameof(IsDarkTheme));
        Raise(nameof(ThemeToggleText));
        Raise(nameof(ThemeToggleName));
        _applyTheme?.Invoke(IsDarkTheme);
    }

    /// <summary>
    /// Moves the rail and the content to one screen. Switching to Casting runs its open trigger,
    /// so the background warm-up starts where the user's own work begins; leaving Casting stops
    /// the one player before the switch, so no preview plays under another screen.
    /// </summary>
    internal void ShowScreen(AppScreen screen)
    {
        if (ActiveScreen == screen)
            return;
        AppScreen previous = ActiveScreen;
        if (previous == AppScreen.Casting && screen != AppScreen.Casting)
            Casting.NotifyCastingClosed();
        if (previous == AppScreen.Review && screen != AppScreen.Review)
            ClearMergeStaging();
        if (previous == AppScreen.Voice && screen != AppScreen.Voice)
            Voice.DiscardSource();
        ActiveScreen = screen;
        RaiseActiveScreen();
        if (screen == AppScreen.Casting)
            Casting.NotifyCastingOpened();
        if (screen == AppScreen.CarryOver)
            RefreshCarryOverScreen();
        SyncShellStatus();
    }

    /// <summary>
    /// Appends the failure's one error row to the Activity dock. A caller must not also emit the
    /// same failure through the sink, because one failure is one row.
    /// </summary>
    internal void NoteFailure(AppScreen screen, string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        Activity.NoteFailure(ScopeFor(screen), message);
    }

    /// <summary>
    /// Appends the warning's one row to the Activity dock. A warning states a degraded fact the
    /// user can act on, so it never expands a collapsed dock and never hides an Error row.
    /// </summary>
    internal void NoteWarning(AppScreen screen, string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        Activity.Note(StoneText.App.Activity.ActivityKind.Warning, ScopeFor(screen), message);
    }

    private static StoneText.App.Activity.ActivityScope ScopeFor(AppScreen screen) => screen switch
    {
        AppScreen.Book => StoneText.App.Activity.ActivityScope.Book,
        AppScreen.Review => StoneText.App.Activity.ActivityScope.Review,
        AppScreen.CarryOver => StoneText.App.Activity.ActivityScope.CarryOver,
        AppScreen.Casting => StoneText.App.Activity.ActivityScope.Casting,
        AppScreen.Conversion => StoneText.App.Activity.ActivityScope.Conversion,
        AppScreen.Voice => StoneText.App.Activity.ActivityScope.Voice,
        _ => StoneText.App.Activity.ActivityScope.App,
    };

    /// <summary>Publishes every rail status and the lock mark and reason.</summary>
    private void SyncShellStatus()
    {
        Raise(nameof(BookScreenStatus));
        Raise(nameof(ChapterCountText));
        Raise(nameof(ReviewScreenStatus));
        Raise(nameof(CarryOverScreenStatus));
        Raise(nameof(CastingScreenStatus));
        Raise(nameof(ConversionScreenStatus));
        Raise(nameof(HasBook));
        Raise(nameof(HasBookLock));
        Raise(nameof(BookLockReason));
        SyncRail();
    }

    private void RaiseActiveScreen()
    {
        Raise(nameof(IsBookActive));
        Raise(nameof(IsReviewActive));
        Raise(nameof(IsCarryOverActive));
        Raise(nameof(IsCastingActive));
        Raise(nameof(IsConversionActive));
        Raise(nameof(IsSettingsActive));
        Raise(nameof(IsHelpActive));
        Raise(nameof(IsVoiceActive));
    }

    private void OnCastingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CastingViewModel.IsReady):
            case nameof(CastingViewModel.ReadinessText):
            case nameof(CastingViewModel.IsWarmingUp):
            case nameof(CastingViewModel.WarmupProgressText):
            case nameof(CastingViewModel.IsRefreshing):
            case nameof(CastingViewModel.CatalogProblemText):
                SyncShellStatus();
                break;
        }
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
}
