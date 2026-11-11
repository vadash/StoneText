using System.Windows.Input;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>Which screen the one window shows: the six numbered steps, Settings, and Voice.</summary>
internal enum AppScreen
{
    Book,
    Review,
    FixUp,
    CarryOver,
    Casting,
    Conversion,
    Settings,
    Voice,
}

/// <summary>
/// The window's shell: the active screen, each screen's own status line, the lock mark the rail
/// shows, and the bottom line that carries only what the active screen does not already show.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly TtsProviderRegistry _providers;
    private AppScreen _latestFailureScreen;
    private string _latestFailureMessage = "";

    /// <summary>The screen the rail has active; moved only through <see cref="ShowScreen"/>.</summary>
    public AppScreen ActiveScreen { get; private set; }

    public bool IsBookActive => ActiveScreen == AppScreen.Book;

    public bool IsReviewActive => ActiveScreen == AppScreen.Review;

    public bool IsVoiceFixActive => ActiveScreen == AppScreen.FixUp;

    public bool IsCarryOverActive => ActiveScreen == AppScreen.CarryOver;

    public bool IsCastingActive => ActiveScreen == AppScreen.Casting;

    public bool IsConversionActive => ActiveScreen == AppScreen.Conversion;

    public bool IsSettingsActive => ActiveScreen == AppScreen.Settings;

    public bool IsVoiceActive => ActiveScreen == AppScreen.Voice;

    /// <summary>The Book line under its rail name: the chapters included, or that no book is open.</summary>
    public string BookScreenStatus
    {
        get
        {
            IReadOnlyList<ChapterInclusion> chapters = _workflow.ReadSnapshot().Chapters;
            if (chapters.Count == 0)
                return "No book imported";
            int included = chapters.Count(chapter => chapter.Included);
            return $"{included} of {chapters.Count} chapters included";
        }
    }

    /// <summary>The Review line under its rail name: the review rows the analysis published.</summary>
    public string ReviewScreenStatus =>
        ReviewRows.Count == 0 ? "No characters" : $"{ReviewRows.Count} characters";

    /// <summary>
    /// The Fix-up line under its rail name: Not run, block progress, Corrected (n), Skipped, or the
    /// named error. It reads the book live, so the rail follows a pass while the pane is away.
    /// </summary>
    public string VoiceFixScreenStatus => _workflow.ReadSnapshot().VoiceFix.RailText;

    /// <summary>The Casting line under its rail name: the workflow's readiness gate as a word.</summary>
    public string CastingScreenStatus => Casting.IsReady ? "Ready" : "Not ready";

    /// <summary>The Conversion line under its rail name: one short word for the live phase.</summary>
    public string ConversionScreenStatus => _workflow.ReadSnapshot().Conversion.Phase switch
    {
        ConversionPhase.Idle => "Not started",
        ConversionPhase.Synthesizing => "Synthesizing",
        ConversionPhase.Exporting => "Exporting",
        ConversionPhase.Finalizing => "Finalizing",
        ConversionPhase.Finalized => "Finalized",
        ConversionPhase.Cleaning => "Cleaning",
        ConversionPhase.CleanupPending => "Cleanup pending",
        ConversionPhase.Completed => "Complete",
        ConversionPhase.Failed => "Failed",
        ConversionPhase.Cancelled => "Cancelled",
        _ => throw new InvalidOperationException(
            $"No rail status is defined for {_workflow.ReadSnapshot().Conversion.Phase}."),
    };

    /// <summary>Whether a book is imported; the Book screen's empty state is its inverse.</summary>
    public bool HasBook => _workflow.ReadSnapshot().HasImport;

    /// <summary>Whether the rail marks Book, Review, Fix-up, and Casting with the lock.</summary>
    public bool HasBookLock => _workflow.ReadSnapshot().IsBookLocked;

    /// <summary>The one reason line the rail shows while the lock holds.</summary>
    public string BookLockReason => ConversionLockedText;

    /// <summary>
    /// The bottom line: what the active screen does not already show — readiness off Casting,
    /// stage off Conversion — plus catalog and warm-up progress, the latest failure's owning
    /// screen, and an unavailable provider's reason. Every provider available contributes
    /// nothing, because the picker bands already name them.
    /// </summary>
    public string BottomStatusText
    {
        get
        {
            List<string> segments = [];
            if (!IsCastingActive && Casting.ReadinessText.Length > 0)
                segments.Add(Casting.ReadinessText);
            if (!IsConversionActive && ConversionStageText.Length > 0)
                segments.Add(ConversionStageText);
            if (ProviderProblemText.Length > 0)
                segments.Add(ProviderProblemText);
            if (Casting.IsRefreshing)
                segments.Add("Catalog: refreshing.");
            if (!IsCastingActive && Casting.CatalogProblemText.Length > 0)
                segments.Add(Casting.CatalogProblemText);
            if (Casting.WarmupProgressText.Length > 0)
                segments.Add(Casting.WarmupProgressText);
            if (_latestFailureMessage.Length > 0 && _latestFailureScreen != ActiveScreen)
                segments.Add($"Latest failure on {ScreenName(_latestFailureScreen)}: {_latestFailureMessage}");
            return string.Join("  ", segments.Distinct(StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Whether a provider declared itself unavailable at startup, which paints the bottom line as
    /// a failure. It is derived from the registry's captured descriptions, so it never changes
    /// during a session and never restates a healthy provider.
    /// </summary>
    public bool HasProviderProblem => ProviderProblemText.Length > 0;

    /// <summary>
    /// The unavailable providers' one line: the provider's product label and its own reason,
    /// joined when more than one cannot run. Available providers stay out, because the picker
    /// bands already show them.
    /// </summary>
    private string ProviderProblemText => string.Join(
        "; ",
        _providers.Descriptions
            .Where(description => !description.Available)
            .Select(description =>
                $"{VoiceDisplay.ProviderLabel(description.ProviderId)} unavailable: {description.AvailabilityReason ?? "no reason given"}"));

    public ICommand ShowBookCommand { get; }

    public ICommand ShowReviewCommand { get; }

    /// <summary>Moves to the fix-up stop; a book with no loaded entry lands on Carry-over instead.</summary>
    public ICommand ShowVoiceFixCommand { get; }

    /// <summary>Moves to Carry-over; enabled exactly while a carry-over source is attached.</summary>
    public ICommand ShowCarryOverCommand { get; }

    public ICommand ShowCastingCommand { get; }

    public ICommand ShowConversionCommand { get; }

    public ICommand ShowSettingsCommand { get; }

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
    /// the one player before the switch, so no preview plays under another screen. A fix-up stop
    /// with no loaded entry is the offline default and passes straight through to Carry-over, so
    /// the rail never stops on a screen that offers nothing to do.
    /// </summary>
    internal void ShowScreen(AppScreen screen)
    {
        if (screen == AppScreen.FixUp && !HasVoiceFixEntries)
            screen = AppScreen.CarryOver;
        if (ActiveScreen == screen)
            return;
        AppScreen previous = ActiveScreen;
        if (previous == AppScreen.Casting && screen != AppScreen.Casting)
            Casting.NotifyCastingClosed();
        if (previous == AppScreen.Review && screen != AppScreen.Review)
            ClearMergeStaging();
        ActiveScreen = screen;
        RaiseActiveScreen();
        if (screen == AppScreen.Casting)
            Casting.NotifyCastingOpened();
        if (screen == AppScreen.FixUp)
            PublishVoiceFixStage();
        if (screen == AppScreen.CarryOver)
            RefreshCarryOverScreen();
        SyncShellStatus();
    }

    /// <summary>
    /// Records the latest visible failure and its owning screen, so the bottom line can name that
    /// screen whenever the user is looking at another one.
    /// </summary>
    internal void NoteFailure(AppScreen screen, string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        _latestFailureScreen = screen;
        _latestFailureMessage = message;
        Raise(nameof(BottomStatusText));
    }

    /// <summary>Publishes every rail status, the lock mark and reason, and the bottom line.</summary>
    private void SyncShellStatus()
    {
        Raise(nameof(BookScreenStatus));
        Raise(nameof(ReviewScreenStatus));
        Raise(nameof(VoiceFixScreenStatus));
        Raise(nameof(CarryOverScreenStatus));
        Raise(nameof(CastingScreenStatus));
        Raise(nameof(ConversionScreenStatus));
        Raise(nameof(HasBook));
        Raise(nameof(HasBookLock));
        Raise(nameof(BookLockReason));
        Raise(nameof(BottomStatusText));
        Raise(nameof(HasProviderProblem));
    }

    private void RaiseActiveScreen()
    {
        Raise(nameof(IsBookActive));
        Raise(nameof(IsReviewActive));
        Raise(nameof(IsVoiceFixActive));
        Raise(nameof(IsCarryOverActive));
        Raise(nameof(IsCastingActive));
        Raise(nameof(IsConversionActive));
        Raise(nameof(IsSettingsActive));
        Raise(nameof(IsVoiceActive));
        Raise(nameof(BottomStatusText));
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

    private static string ScreenName(AppScreen screen) => screen switch
    {
        AppScreen.Book => "Book",
        AppScreen.Review => "Review",
        AppScreen.FixUp => "Fix-up",
        AppScreen.CarryOver => "Carry-over",
        AppScreen.Casting => "Casting",
        AppScreen.Conversion => "Conversion",
        AppScreen.Settings => "Settings",
        AppScreen.Voice => "Voice",
        _ => throw new InvalidOperationException($"No screen name is defined for {screen}."),
    };

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
}
