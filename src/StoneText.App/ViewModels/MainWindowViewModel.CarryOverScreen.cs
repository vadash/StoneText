using System.Windows.Input;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Carry-over screen projects one pending review snapshot. The rail reads the live book, while
/// the screen keeps the rows, counts, caption, and notice from one visit. The first analysis that
/// builds a review opens the screen once per book.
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

    /// <summary>Legacy applied-layer drop command retained until slice 2 replaces the actions.</summary>
    public ICommand DropCarriedVoiceCommand { get; }

    /// <summary>Legacy applied-layer restore command retained until slice 2 replaces the actions.</summary>
    public ICommand RestoreCarriedVoiceCommand { get; }

    /// <summary>The live rail line: source state before analysis, then the pending review counts.</summary>
    public string CarryOverScreenStatus
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            if (book.CarryOver is null)
                return "No previous cast";
            if (book.CarryOverReview is null)
                return "Not matched yet";
            return CarryOverScreen.From(book).SummaryText;
        }
    }

    /// <summary>The attached source file name captured with the screen's snapshot.</summary>
    public string CarryOverScreenSourceText => _carryOverSourceText;

    /// <summary>Whether the captured snapshot holds a source file name.</summary>
    public bool HasCarryOverScreenSource => _hasCarryOverScreenSource;

    /// <summary>Whether the captured snapshot holds a review summary, including an all-minor review.</summary>
    public bool HasCarryOverSummary => _carryOverSummaryText.Length > 0;

    /// <summary>Whether the captured snapshot holds a notice line.</summary>
    public bool HasCarryOverNotice => _carryOverNoticeText.Length > 0;

    /// <summary>The Certain rows from the last visit.</summary>
    public IReadOnlyList<CarryOverRow> CarryOverCertainRows => _carryOverCertainRows;

    /// <summary>The Uncertain rows from the last visit.</summary>
    public IReadOnlyList<CarryOverRow> CarryOverUncertainRows => _carryOverUncertainRows;

    /// <summary>Whether the Certain heading and rows are visible.</summary>
    public bool HasCarryOverCertain => _carryOverCertainRows.Count > 0;

    /// <summary>Whether the Uncertain heading and rows are visible.</summary>
    public bool HasCarryOverUncertain => _carryOverUncertainRows.Count > 0;

    /// <summary>The review summary captured from the last visit.</summary>
    public string CarryOverSummaryText => _carryOverSummaryText;

    /// <summary>The notice captured from the last visit, or empty when rows need no explanation.</summary>
    public string CarryOverNoticeText => _carryOverNoticeText;

    /// <summary>Stores every screen line from one book snapshot.</summary>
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
    }

    private void DropCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.DropCarriedVoice(roleKey);
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    private void RestoreCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.RestoreCarriedVoice(roleKey);
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    /// <summary>Re-arms the first-review navigation for a fresh import.</summary>
    internal void ResetCarryOverScreenSwitch() => _carryOverSwitchSpent = false;

    /// <summary>Opens the first pending review once, or refreshes it when already active.</summary>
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
            return "Analyze the book to match characters.";
        if (review.Candidates.Any(candidate => candidate.ImportantUnmatched))
            return "Important source characters have no destination match.";
        if (screen.IsEmpty && review.MinorHiddenCount > 0)
            return "All matched characters are hidden as minor.";
        return screen.IsEmpty ? "No character name matched the source." : "";
    }
}
