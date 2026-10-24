using System.Collections.ObjectModel;
using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.ViewModels;

/// <summary>
/// UI view model for the import control, chapter edge view, the analysis review with its
/// explicit rename/merge commands over selected rows, and the casting picker.
/// Import and analysis work runs off the dispatcher; rows and failure messages are marshalled
/// back to the caller's context.
/// </summary>
internal sealed class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly BookWorkflow _workflow;
    private readonly Action<Action> _marshal;
    private bool _importing;
    private ConversionWorkspace.AnalysisRunScope? _analysisRun;

    public MainWindowViewModel(BookWorkflow workflow, EdgeProvider edgeProvider, Action<Action> marshal)
    {
        _workflow = workflow;
        _marshal = marshal;
        Casting = new CastingViewModel(workflow, edgeProvider, marshal, new MediaPlayerPreviewPlayer());
        ImportCommand = new RelayCommand(() => _ = ImportAsync(), () => !_importing && !_workflow.IsAnalysisInFlight);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => CanAnalyze);
        CancelAnalysisCommand = new RelayCommand(() => _workflow.CancelAnalysis(), () => IsAnalyzing);
        RenameCommand = new RelayCommand(RenameSelected, parameter => CanEditReview && SelectedRows(parameter).Count() == 1);
        MergeCommand = new RelayCommand(MergeSelected, parameter => CanEditReview && SelectedRows(parameter).Count() >= 2);
    }

    /// <summary>
    /// Convenience wiring for hosts that never cast: the casting provider resolves to one whose
    /// worker assets are missing, so every casting operation fails visibly through the normal
    /// provider contract instead of silently pretending to work.
    /// </summary>
    public MainWindowViewModel(BookWorkflow workflow, Action<Action> marshal)
        : this(workflow, new EdgeProvider(new EdgeProviderOptions
        {
            PythonExecutable = "",
            WorkerScript = "",
            WorkingDirectory = "",
        }), marshal)
    {
    }

    /// <summary>The casting picker; it works on the live import because previews go to its preview area.</summary>
    public CastingViewModel Casting { get; }

    /// <summary>
    /// One analysis attempt per conversion: the command runs only with a live import that has
    /// not started its attempt yet. Success, failure, and cancellation all keep it disabled
    /// until the next import resets the conversion, so a repeat click can never surface the
    /// workflow's already-ran failure after a completed review.
    /// </summary>
    private bool CanAnalyze =>
        !_importing && !_workflow.IsAnalysisInFlight
        && _workflow.CurrentImport is not null
        && !_workflow.AnalysisAttempted;

    /// <summary>
    /// Review edits operate on the live analysis: they gate during import and analysis work and
    /// whenever no successful result is committed (unanalysed, cancelled, failed, or after a
    /// fresh import cleared the review).
    /// </summary>
    private bool CanEditReview => !_importing && !_workflow.IsAnalysisInFlight && _workflow.CurrentAnalysis is not null;

    public ObservableCollection<ChapterRowViewModel> Rows { get; } = [];

    public ObservableCollection<CharacterReviewRowViewModel> ReviewRows { get; } = [];

    public ICommand ImportCommand { get; }

    public ICommand AnalyzeCommand { get; }

    public ICommand CancelAnalysisCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand MergeCommand { get; }

    /// <summary>True while an analysis run owns the worker; gates Analyze and enables Cancel.</summary>
    public bool IsAnalyzing => _workflow.IsAnalysisInFlight;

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

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Set by the view while a window close is draining the analysis: the settlement keeps its
    /// visible worker-side accounting, but no dialog interrupts the close.
    /// </summary>
    public bool SuppressAnalysisFailures { get; set; }

    /// <summary>Set by the view; returns the picked EPUB path or null when cancelled.</summary>
    public Func<string?>? PickEpubPath { get; set; }

    /// <summary>Raised on the caller's context with a user-visible import failure message.</summary>
    public event Action<string>? ImportFailed;

    /// <summary>Raised on the caller's context with a user-visible analysis failure message.</summary>
    public event Action<string>? AnalysisFailed;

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
        if (_workflow.IsAnalysisInFlight || _importing)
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
                () => _workflow.Analyze(_analysisRun.Token, progress),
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
        ReplaceReviewRows(_workflow.CurrentAnalysis);
    }

    /// <summary>
    /// Merges the two or more selected rows through the workflow and rebuilds the ranked review
    /// from the new result. The workflow owns identity/alias/count retention; the rebuild drops
    /// the view's selection, so merge gates again.
    /// </summary>
    private void MergeSelected(object? parameter)
    {
        _workflow.MergeCharacters(SelectedRows(parameter).Select(row => row.CharacterId).ToArray());
        ReplaceReviewRows(_workflow.CurrentAnalysis);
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
        ReplaceReviewRows(_workflow.CurrentAnalysis);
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
