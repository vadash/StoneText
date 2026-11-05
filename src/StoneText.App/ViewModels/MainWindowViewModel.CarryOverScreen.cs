using System.Windows.Input;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Carry-over screen: the report of the layer the analysis applied from the attached source.
/// The screen renders the one book snapshot it takes when the rail moves to it, so its rows,
/// counts, caption, and notice always describe the same read of the book. The rail line below its
/// name stays live instead, because it must follow the book while the analysis and the cast
/// change. The rail moves here once per book, on the first analysis that applied a carried layer;
/// a later carrying analysis leaves the user where they are. Drop and Restore write through the
/// workflow and project the new snapshot, so every line the screen shows repaints from that write.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private IReadOnlyList<CarryOverRow> _carryOverRows = [];
    private string _carryOverSummaryText = "";
    private string _carryOverSourceText = "";
    private string _carryOverNoticeText = "";
    private bool _hasCarryOverScreenSource;
    private bool _carryOverSwitchSpent;

    /// <summary>
    /// Drops the carried voice of the row the command is given. The role key travels as the
    /// command parameter because a projected row is a value and not a mutable view model; the
    /// workflow removes the assignment and the hint, then the screen repaints from the new
    /// snapshot.
    /// </summary>
    public ICommand DropCarriedVoiceCommand { get; }

    /// <summary>
    /// Restores the carried voice of a row the user dropped, then repaints from the new snapshot.
    /// A row that is not user-dropped leaves the book as it is.
    /// </summary>
    public ICommand RestoreCarriedVoiceCommand { get; }

    /// <summary>
    /// The rail line under the Carry-over name: the absence of a source, the absence of a match
    /// attempt, or the kept and moved counts of the applied layer. It reads the book live on each
    /// request, so the rail follows the book while the screen keeps the snapshot of its visit.
    /// </summary>
    public string CarryOverScreenStatus
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            if (book.CarryOver is null)
                return "No previous cast";
            if (book.CarriedCast is null)
                return "Not matched yet";
            CarryOverScreen screen = CarryOverScreen.From(book);
            return $"{screen.Kept} kept · {screen.Moved} moved";
        }
    }

    /// <summary>
    /// The file the visit's snapshot reported from: the applied layer's own name, because it is the
    /// file the rows came from, and the attached source's name before any layer exists. Empty with
    /// no source, so the caption never reads "From " alone.
    /// </summary>
    public string CarryOverScreenSourceText => _carryOverSourceText;

    /// <summary>
    /// Whether the visit's snapshot held a file to report, so the caption shows with the text it
    /// was captured with. The attached source changes after the render without repainting the
    /// caption.
    /// </summary>
    public bool HasCarryOverScreenSource => _hasCarryOverScreenSource;

    /// <summary>Whether the visit's snapshot held a layer, so the summary line shows even when every row is hidden.</summary>
    public bool HasCarryOverSummary => _carryOverSummaryText.Length > 0;

    /// <summary>Whether the visit's snapshot captured a notice line.</summary>
    public bool HasCarryOverNotice => _carryOverNoticeText.Length > 0;

    /// <summary>The rows the projection published on the last visit; the screen never edits them.</summary>
    public IReadOnlyList<CarryOverRow> CarryOverRows => _carryOverRows;

    /// <summary>The projection's one summary sentence from the last visit, empty while that snapshot held no layer.</summary>
    public string CarryOverSummaryText => _carryOverSummaryText;

    /// <summary>
    /// The one line the visit's snapshot showed instead of rows. It is empty exactly when that
    /// snapshot held an applied layer with at least one carried row, so a layer whose rows are all
    /// minor or voiceless keeps its summary and shows no notice.
    /// </summary>
    public string CarryOverNoticeText => _carryOverNoticeText;

    /// <summary>
    /// Takes the one snapshot the screen renders, projects it once, and stores every line the
    /// screen shows from it, so the rows, the summary, the caption, and the notice cannot describe
    /// two states of the book. The rail line is raised with them and re-reads the book live.
    /// </summary>
    private void RefreshCarryOverScreen()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        CarryOverScreen screen = CarryOverScreen.From(book);
        _carryOverRows = screen.Rows;
        _carryOverSummaryText = book.CarriedCast is null ? "" : screen.SummaryText;
        string? fileName = book.CarriedCast?.SourceFileName ?? book.CarryOver?.FileName;
        _carryOverSourceText = fileName is null ? "" : $"From {fileName}";
        _hasCarryOverScreenSource = fileName is not null;
        _carryOverNoticeText = NoticeOf(book);
        Raise(nameof(CarryOverRows));
        Raise(nameof(CarryOverSummaryText));
        Raise(nameof(HasCarryOverSummary));
        Raise(nameof(CarryOverScreenSourceText));
        Raise(nameof(HasCarryOverScreenSource));
        Raise(nameof(CarryOverNoticeText));
        Raise(nameof(HasCarryOverNotice));
        Raise(nameof(CarryOverScreenStatus));
    }

    /// <summary>
    /// Writes the drop through the workflow and repaints the screen from the new snapshot. A null
    /// parameter is ignored, so a stray command invocation never throws into a binding. The write
    /// changes a casting role's assignment too, so the casting rows rebuild with the repaint: they
    /// are built once and never patched, and would otherwise keep showing the dropped voice.
    /// </summary>
    private void DropCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.DropCarriedVoice(roleKey);
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    /// <summary>
    /// Writes the restore through the workflow and repaints the screen from the new snapshot. A
    /// null parameter is ignored for the same reason as <see cref="DropCarriedVoice"/>. The restored
    /// assignment reaches the casting screen the same way the drop leaves it: through a row rebuild.
    /// </summary>
    private void RestoreCarriedVoice(string? roleKey)
    {
        if (roleKey is null)
            return;
        _workflow.RestoreCarriedVoice(roleKey);
        Casting.RefreshRoles();
        RefreshCarryOverScreen();
    }

    /// <summary>
    /// Re-arms the one automatic move to this screen. A fresh import starts a new book with no
    /// analysis and no layer, so the previous book's spent move must not survive the import:
    /// without this reset the next book could never show its own report.
    /// </summary>
    internal void ResetCarryOverScreenSwitch() => _carryOverSwitchSpent = false;

    /// <summary>
    /// Runs after a successful analysis and before the Review advance. The applied layer, not the
    /// analysis path, is the trigger, because only a layer gives this screen rows to report. The
    /// first carrying analysis of the current book moves the rail here from any screen, so the
    /// outcome is seen even when the user moved away while the model ran. A later carrying
    /// analysis of the same book leaves the user where they are, because the report is a result to
    /// consult rather than a step they must pass through again; when this screen is the active
    /// one, its snapshot is refreshed so the new rows replace the old ones.
    /// </summary>
    internal void AfterCarryOverAnalysis()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        if (book.CarriedCast is not null && !_carryOverSwitchSpent)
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

    /// <summary>
    /// The notice the given snapshot shows, in precedence order: no source, a failed analysis, a
    /// layer that matched nothing, an applied layer, and finally a book that is only waiting for
    /// its analysis.
    /// </summary>
    private static string NoticeOf(BookSnapshot book)
    {
        if (book.CarryOver is null)
            return "Attach a carry-over source on the Book screen to match characters.";
        if (book.AnalysisAttempted && book.Analysis is null)
            return "The analysis has not succeeded.";
        if (book.CarriedCast is { } layer)
            return layer.MatchCount == 0 ? "No character name matched the source." : "";
        return "Analyze the book to match characters.";
    }
}
