using System.Collections.ObjectModel;
using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.ViewModels;

/// <summary>Analysis progress, import, and the explicit review edits over the selected rows.</summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private int _analysisPercent;

    /// <summary>Coarse worker phase progress (0-100) shown while the analysis runs.</summary>
    public int AnalysisPercent
    {
        get => _analysisPercent;
        private set
        {
            if (_analysisPercent == value) return;
            _analysisPercent = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AnalysisPercent)));
        }
    }

    private string _analysisStage = "";

    /// <summary>
    /// The attribution limitation, stated plainly next to the review it qualifies: BookNLP's
    /// speaker attribution is best-effort, the rows below can be wrong or incomplete, a rename
    /// moves the display name only, and a merged row cannot be split back apart.
    /// </summary>
    public string AttributionLimitation { get; } =
        "Character attribution is automatic and best-effort: names, aliases, and the dialogue "
        + "samples below may be wrong, incomplete, or missing. Review them before use. Renaming "
        + "changes the display name only, and a merged row cannot be split apart.";

    /// <summary>The worker's current phase label; a live UI line while the model works.</summary>
    public string AnalysisStage
    {
        get => _analysisStage;
        private set
        {
            if (_analysisStage == value) return;
            _analysisStage = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AnalysisStage)));
        }
    }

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
        if (path is null || !CanImport)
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
            // A fresh import resets the one-attempt gate: requery so Analyze enables promptly
            // instead of waiting for an ambient CommandManager requery.
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Analyzes the included chapters off the dispatcher and fills the read-only review rows.
    /// Every analysis failure is visible and never leaves a partial review behind. Cancellation
    /// is graceful first: the worker is asked to stop, then terminated after its grace period,
    /// and a cancelled run can never commit a result.
    /// </summary>
    public async Task AnalyzeAsync()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        if (_importing || book.AnalysisInFlight || book.IsBookLocked)
            return;

        _analysisRun = _workflow.BeginAnalysisRun();
        AnalysisPercent = 0;
        AnalysisStage = "starting worker";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAnalyzing)));
        CommandManager.InvalidateRequerySuggested();
        try
        {
            // Progress<T> captures the dispatcher's context at construction: worker phase
            // updates land on the UI thread without extra marshalling.
            var progress = new System.Progress<WorkerProtocol.AnalysisProgress>(update =>
            {
                AnalysisPercent = update.Percent;
                AnalysisStage = update.Stage;
            });
            AnalysisResult result = await Task.Run(
                () => _workflow.Analyze(progress, _analysisRun.Token),
                _analysisRun.Token).ConfigureAwait(true);
            _marshal(() =>
            {
                AnalysisPercent = 100;
                AnalysisStage = "complete";
                ReplaceReviewRows(result);
            });
        }
        catch (AnalysisFailedException failure)
        {
            _marshal(() =>
            {
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke(failure.Message);
            });
        }
        catch (OperationCanceledException) when (_analysisRun.IsCancellationRequested)
        {
            // Cancellation before the workflow started still reads as a visible cancellation.
            _marshal(() =>
            {
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke("Analysis was cancelled; no result was committed.");
            });
        }
        catch (Exception unexpected)
        {
            _marshal(() =>
            {
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke($"Analysis failed: {unexpected.Message}");
            });
        }
        finally
        {
            _analysisRun.Dispose();
            _analysisRun = null;
            _marshal(() =>
            {
                // The run settled in Dispose; publish the flight change to the bindings and
                // requery the gates it moved.
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAnalyzing)));
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Commits the single selected row's proposed name through the workflow and rebuilds the
    /// ranked review from the new result. Only the display name moves; the workflow owns the
    /// attribution invariants. The rebuild drops the view's selection, so rename gates again.
    /// </summary>
    private void RenameSelected(object? parameter)
    {
        CharacterReviewRowViewModel row = SelectedRows(parameter).Single();
        _workflow.RenameCharacter(row.CharacterId, row.ProposedName);
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
    }

    /// <summary>
    /// Merges the two or more selected rows through the workflow and rebuilds the ranked review
    /// from the new result. The workflow owns identity/alias/count retention; the rebuild drops
    /// the view's selection, so merge gates again.
    /// </summary>
    private void MergeSelected(object? parameter)
    {
        _workflow.MergeCharacters(SelectedRows(parameter).Select(row => row.CharacterId).ToArray());
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
    }

    /// <summary>
    /// The rename/merge commands receive the view's selected review rows as their command
    /// parameter (an IList of row view models); anything else reads as no selection.
    /// </summary>
    private static IEnumerable<CharacterReviewRowViewModel> SelectedRows(object? parameter) =>
        parameter is System.Collections.IList rows ? rows.Cast<CharacterReviewRowViewModel>() : [];

    private void ReplaceRows(ImportResult result)
    {
        Rows.Clear();
        foreach (Chapter chapter in ChapterEdgeRows.Select(result.Chapters))
            Rows.Add(new ChapterRowViewModel(chapter));
        // A fresh import invalidates the previous analysis; the review area empties with it.
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
        // The new conversion's preview area starts empty, so any running preview stops with it.
        Casting.ResetForNewImport();
    }

    private void ReplaceReviewRows(AnalysisResult? result)
    {
        ReviewRows.Clear();
        if (result is null)
            return;
        int rank = 1;
        foreach (CharacterReview character in result.Characters)
            ReviewRows.Add(new CharacterReviewRowViewModel(character, rank++));
        // The cast roles follow the live analysis: new, renamed, and merged rows replace the
        // role list; assignments and readiness re-read from the workflow.
        Casting.RefreshRoles();
    }
}
