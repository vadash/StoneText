using System.Collections.ObjectModel;
using System.Windows.Input;
using StoneText.App.BookProcessing;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// UI view model for the import control and chapter edge view. Import work runs off the
/// dispatcher; rows and failure messages are marshalled back to the caller's context.
/// </summary>
internal sealed class MainWindowViewModel
{
    private readonly BookWorkflow _workflow;
    private readonly Action<Action> _marshal;
    private bool _importing;

    public MainWindowViewModel(BookWorkflow workflow, Action<Action> marshal)
    {
        _workflow = workflow;
        _marshal = marshal;
        ImportCommand = new RelayCommand(() => _ = ImportAsync());
    }

    public ObservableCollection<ChapterRowViewModel> Rows { get; } = [];

    public ICommand ImportCommand { get; }

    /// <summary>Set by the view; returns the picked EPUB path or null when cancelled.</summary>
    public Func<string?>? PickEpubPath { get; set; }

    /// <summary>Raised on the caller's context with a user-visible failure message.</summary>
    public event Action<string>? ImportFailed;

    public async Task ImportAsync()
    {
        if (_importing || PickEpubPath is null)
            return;
        string? path = PickEpubPath();
        await ImportPathAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// Runs the import for the picked EPUB path; null is a cancelled pick. Import work runs
    /// off the dispatcher; rows and failures are marshalled back to the dispatcher.
    /// </summary>
    public async Task ImportPathAsync(string? path)
    {
        if (_importing || path is null)
            return;

        _importing = true;
        try
        {
            ImportResult result = await Task.Run(() => _workflow.Import(path)).ConfigureAwait(true);
            _marshal(() => ReplaceRows(result));
        }
        catch (ImportFailedException failure)
        {
            _marshal(() => ImportFailed?.Invoke(failure.Message));
        }
        catch (Exception unexpected)
        {
            _marshal(() => ImportFailed?.Invoke($"Import failed: {unexpected.Message}"));
        }
        finally
        {
            _importing = false;
        }
    }

    private void ReplaceRows(ImportResult result)
    {
        Rows.Clear();
        foreach (Chapter chapter in ChapterEdgeRows.Select(result.Chapters))
            Rows.Add(new ChapterRowViewModel(chapter));
    }
}
