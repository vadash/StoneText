using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Carry-over screen: the read-only report of the layer the analysis applied from the attached
/// source. Every line reads the book snapshot, so a row, a count, and the rail line can never
/// describe two states of the book. The screen edits nothing; the action column belongs to a later
/// step.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private IReadOnlyList<CarryOverRow> _carryOverRows = [];

    /// <summary>
    /// The rail line under the Carry-over name: the absence of a source, the absence of a match
    /// attempt, or the kept and moved counts of the applied layer.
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
    /// The file the screen reports from: the applied layer's own name, because it is the file the
    /// rows came from, and the attached source's name before any layer exists. Empty with no
    /// source, so the caption never reads "From " alone.
    /// </summary>
    public string CarryOverScreenSourceText
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            string? fileName = book.CarriedCast?.SourceFileName ?? book.CarryOver?.FileName;
            return fileName is null ? "" : $"From {fileName}";
        }
    }

    /// <summary>Whether a layer exists, so the summary line shows even when every row is hidden.</summary>
    public bool HasCarryOverSummary => _workflow.ReadSnapshot().CarriedCast is not null;

    /// <summary>Whether the screen has one notice line to show.</summary>
    public bool HasCarryOverNotice => CarryOverNoticeText.Length > 0;

    /// <summary>The rows the projection published on the last visit; the screen never edits them.</summary>
    public IReadOnlyList<CarryOverRow> CarryOverRows => _carryOverRows;

    /// <summary>The projection's one summary sentence, empty while no layer exists.</summary>
    public string CarryOverSummaryText
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return book.CarriedCast is null ? "" : CarryOverScreen.From(book).SummaryText;
        }
    }

    /// <summary>
    /// The one line the screen shows until it has rows to report, in precedence order: no source,
    /// a failed analysis, a layer that matched nothing, an applied layer, and finally a book that
    /// is only waiting for its analysis. A layer whose rows are all minor or voiceless keeps its
    /// summary and shows no notice, because zero visible rows still describe a match.
    /// </summary>
    public string CarryOverNoticeText
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            if (book.CarryOver is null)
                return "Attach a carry-over source on the Book screen to match characters.";
            if (book.AnalysisAttempted && book.Analysis is null)
                return "The analysis has not succeeded.";
            if (book.CarriedCast is { } layer)
                return layer.Rows.Count == 0 ? "No character name matched the source." : "";
            return "Analyze the book to match characters.";
        }
    }

    /// <summary>
    /// Takes the one snapshot the screen shows when the rail moves to it, so the rows and every
    /// line derived from them describe the same read.
    /// </summary>
    private void RefreshCarryOverScreen()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        _carryOverRows = book.CarriedCast is null ? [] : CarryOverScreen.From(book).Rows;
        Raise(nameof(CarryOverRows));
        Raise(nameof(CarryOverScreenStatus));
        Raise(nameof(CarryOverScreenSourceText));
        Raise(nameof(HasCarryOverSummary));
        Raise(nameof(HasCarryOverNotice));
        Raise(nameof(CarryOverSummaryText));
        Raise(nameof(CarryOverNoticeText));
    }
}
