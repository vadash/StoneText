using System.Windows.Input;
using StoneText.App.Conversion;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Book screen's carry-over source: one picked exported metadata document, read off the
/// dispatcher, published on the book snapshot together with its file name. The source is a
/// proposal only and moves no cast row.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private bool _readingCarryOver;

    /// <summary>Set by the view; returns the picked book metadata path or null when cancelled.</summary>
    public Func<string?>? PickCarryOverPath { get; set; }

    /// <summary>
    /// The read the carry-over command runs off the dispatcher. A test replaces it to observe the
    /// thread and to hold the read open, exactly as <see cref="PickEpubPath"/> is replaced.
    /// </summary>
    public Func<string, CarryOverSource> ReadCarryOverSource { get; set; } = CarryOverSourceReader.Read;

    /// <summary>Reads one picked document and attaches it to the live book.</summary>
    public ICommand CarryOverCommand { get; }

    /// <summary>
    /// The one carry-over gate: a live import, no analysis, no analysis in flight, no book lock,
    /// and no read of this command already running. An analysis keeps the button disabled for the
    /// rest of the book; only a fresh import or Replace reaches another book, per ADR-0022.
    /// </summary>
    internal static bool CanCarryOver(BookSnapshot book, bool reading) =>
        book.HasImport && book.Analysis is null && !book.AnalysisInFlight && !book.IsBookLocked && !reading;

    /// <summary>The attached source's file name, empty while no source is attached.</summary>
    public string CarryOverSourceName => _workflow.ReadSnapshot().CarryOver?.FileName ?? "";

    /// <summary>Whether a carry-over source is attached, so the name line shows.</summary>
    public bool HasCarryOverSource => _workflow.ReadSnapshot().CarryOver is not null;

    /// <summary>
    /// Raises both carry-over bindings and requeries the command. A successful import calls it
    /// after the rows rebuild, so a source the import cleared disappears from the screen at once.
    /// </summary>
    internal void RaiseCarryOverState()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CarryOverSourceName)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasCarryOverSource)));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Picks one document on the caller's context, reads it off the dispatcher, and attaches the
    /// result to the conversion it was read for. A refusal names its reason on the Book failure
    /// line and keeps the previous source and the book as they stand; an attach that lost its
    /// conversion, because a new import or a finished analysis replaced it, is dropped silently.
    /// </summary>
    internal async Task CarryOverAsync()
    {
        Func<string?>? pick = PickCarryOverPath;
        if (pick is null || !CanCarryOver(_workflow.ReadSnapshot(), _readingCarryOver))
            return;
        if (pick() is not { } path)
            return;
        if (_workflow.ReadSnapshot().Import is not { } import)
            return;
        string conversionId = import.ConversionId;
        BookFailureText = "";
        _readingCarryOver = true;
        RaiseCarryOverState();
        try
        {
            CarryOverSource source = await Task.Run(() => ReadCarryOverSource(path)).ConfigureAwait(true);
            _workflow.AttachCarryOver(conversionId, source);
        }
        catch (CarryOverSourceException failure)
        {
            _marshal(() => BookFailureText = failure.Message);
        }
        catch (Exception unexpected)
        {
            Log.Error(unexpected, "Carry over cast failed while reading {Path}.", path);
            _marshal(() => BookFailureText = $"Carry over cast failed: {unexpected.Message}");
        }
        finally
        {
            _readingCarryOver = false;
            RaiseCarryOverState();
        }
    }
}
