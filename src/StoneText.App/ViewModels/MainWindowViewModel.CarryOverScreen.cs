using System.Windows.Input;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Carry-over screen projects one review snapshot and writes explicit candidate decisions
/// through the workflow. The rail reads the live book; the screen keeps one visit's rows and counts.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private IReadOnlyList<CarryOverRow> _carryOverCertainRows = [];
    private IReadOnlyList<CarryOverRow> _carryOverUncertainRows = [];
    private string _carryOverSummaryText = "";
    private string _carryOverSourceText = "";
    private string _carryOverNoticeText = "";
    private bool _hasCarryOverScreenSource;
    private bool _carryOverSwitchSpent;

    public ICommand SelectCertainCarryOverCommand { get; }
    public ICommand ApplySelectedCarryOverCommand { get; }
    public ICommand RefreshCarryOverMatchesCommand { get; }
    public ICommand ToggleCarryOverCandidateCommand { get; }
    public ICommand DropCarriedVoiceCommand { get; }
    public ICommand ReconfirmCarriedVoiceCommand { get; }

    /// <summary>The live rail line: source state before analysis, then the review counts.</summary>
    public string CarryOverScreenStatus
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            if (book.CarryOver is null)
                return "No previous cast";
            if (book.CarryOverReview is null)
                return book.Analysis is null ? "Not matched yet" : "Refresh matches needed";
            return CarryOverScreen.From(book).SummaryText;
        }
    }

    public string CarryOverScreenSourceText => _carryOverSourceText;
    public bool HasCarryOverScreenSource => _hasCarryOverScreenSource;
    public bool HasCarryOverSummary => _carryOverSummaryText.Length > 0;
    public bool HasCarryOverNotice => _carryOverNoticeText.Length > 0;
    public IReadOnlyList<CarryOverRow> CarryOverCertainRows => _carryOverCertainRows;
    public IReadOnlyList<CarryOverRow> CarryOverUncertainRows => _carryOverUncertainRows;
    public bool HasCarryOverCertain => _carryOverCertainRows.Count > 0;
    public bool HasCarryOverUncertain => _carryOverUncertainRows.Count > 0;
    public string CarryOverSummaryText => _carryOverSummaryText;
    public string CarryOverNoticeText => _carryOverNoticeText;
    private static bool CanEditCarryOver(BookSnapshot book) =>
        book.CarryOverReview is not null && !book.IsBookLocked;

    private static bool CanRefreshCarryOver(BookSnapshot book) =>
        book.CarryOver is not null && book.Analysis is not null && !book.IsBookLocked;

    private void SelectCertainCarryOver()
    {
        _workflow.SelectCertainCarryOver();
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    private void ApplySelectedCarryOver()
    {
        if (!_workflow.ApplySelectedCarryOver())
        {
            RefreshCarryOverScreen();
            return;
        }
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    private void RefreshCarryOverMatches()
    {
        _workflow.RefreshCarryOverMatches();
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    private void ToggleCarryOverCandidate(string? roleKey)
    {
        if (roleKey is null)
            return;
        BookSnapshot book = _workflow.ReadSnapshot();
        CarryOverCandidate? candidate = book.CarryOverReview?.Candidates.FirstOrDefault(row => row.RoleKey == roleKey);
        if (candidate is null)
            return;
        _workflow.SetCarryOverCandidateSelected(roleKey, !candidate.Selected);
        RefreshCarryOverScreen();
    }

    private void DropCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.DropCarriedVoice(roleKey);
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    private void ReconfirmCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.ReconfirmCarriedVoice(roleKey);
        RefreshCarryOverScreen();
    }

    private void RefreshCarryOverScreen()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        CarryOverScreen screen = CarryOverScreen.From(book);
        _carryOverCertainRows = screen.CertainRows;
        _carryOverUncertainRows = screen.UncertainRows;
        _carryOverSummaryText = book.CarryOverReview is null ? "" : screen.SummaryText;
        string? fileName = book.CarryOver?.FileName;
        _carryOverSourceText = fileName is null ? "" : $"From {fileName}";
        _hasCarryOverScreenSource = fileName is not null;
        _carryOverNoticeText = NoticeOf(book, screen);
        Raise(nameof(CarryOverCertainRows));
        Raise(nameof(CarryOverUncertainRows));
        Raise(nameof(HasCarryOverCertain));
        Raise(nameof(HasCarryOverUncertain));
        Raise(nameof(CarryOverSummaryText));
        Raise(nameof(HasCarryOverSummary));
        Raise(nameof(CarryOverScreenSourceText));
        Raise(nameof(HasCarryOverScreenSource));
        Raise(nameof(CarryOverNoticeText));
        Raise(nameof(HasCarryOverNotice));
        Raise(nameof(CarryOverScreenStatus));
        CommandManager.InvalidateRequerySuggested();
    }

    internal void ResetCarryOverScreenSwitch() => _carryOverSwitchSpent = false;

    internal void AfterCarryOverAnalysis()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        if (book.CarryOverReview is not null && !_carryOverSwitchSpent)
        {
            _carryOverSwitchSpent = true;
            if (ActiveScreen == AppScreen.CarryOver)
                RefreshCarryOverScreen();
            else
                ShowScreen(AppScreen.CarryOver);
            return;
        }
        if (ActiveScreen == AppScreen.CarryOver)
            RefreshCarryOverScreen();
    }

    private static string NoticeOf(BookSnapshot book, CarryOverScreen screen)
    {
        if (book.CarryOver is null)
            return "Attach a carry-over source on the Book screen to match characters.";
        if (book.AnalysisAttempted && book.Analysis is null)
            return "The analysis has not succeeded.";
        if (book.CarryOverReview is not { } review)
            return book.Analysis is null ? "Analyze the book to match characters." : "Refresh matches to review this source.";
        if (review.HasStaleApplied)
            return "Reconfirm or drop stale carry-over matches before conversion.";
        if (review.Candidates.Any(candidate => candidate.ImportantUnmatched))
            return "Important source characters have no destination match.";
        if (screen.IsEmpty && review.MinorHiddenCount > 0)
            return "All matched characters are hidden as minor.";
        return screen.IsEmpty ? "No character name matched the source." : "";
    }
}
