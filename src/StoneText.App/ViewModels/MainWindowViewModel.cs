using System.Collections.ObjectModel;
using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// UI view model for the import control, chapter edge view, and the read-only analysis review.
/// Import and analysis work runs off the dispatcher; rows and failure messages are marshalled
/// back to the caller's context.
/// </summary>
internal sealed class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly BookWorkflow _workflow;
    private readonly Action<Action> _marshal;
    private bool _importing;
    private bool _analyzing;
    private CancellationTokenSource? _analysisCancellation;

    public MainWindowViewModel(BookWorkflow workflow, Action<Action> marshal)
    {
        _workflow = workflow;
        _marshal = marshal;
        ImportCommand = new RelayCommand(() => _ = ImportAsync(), () => !_importing && !_analyzing);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => CanAnalyze);
        CancelAnalysisCommand = new RelayCommand(CancelAnalysis, () => _analyzing);
    }

    /// <summary>
    /// One analysis attempt per conversion: the command runs only with a live import that has
    /// not started its attempt yet. Success, failure, and cancellation all keep it disabled
    /// until the next import resets the conversion, so a repeat click can never surface the
    /// workflow's already-ran failure after a completed review.
    /// </summary>
    private bool CanAnalyze =>
        !_importing && !_analyzing
        && _workflow.CurrentImport is not null
        && !_workflow.AnalysisAttempted;

    public ObservableCollection<ChapterRowViewModel> Rows { get; } = [];

    public ObservableCollection<CharacterReviewRowViewModel> ReviewRows { get; } = [];

    public ICommand ImportCommand { get; }

    public ICommand AnalyzeCommand { get; }

    public ICommand CancelAnalysisCommand { get; }

    /// <summary>True while an analysis run owns the worker; gates Analyze and enables Cancel.</summary>
    public bool IsAnalyzing
    {
        get => _analyzing;
        private set
        {
            if (_analyzing == value) return;
            _analyzing = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAnalyzing)));
        }
    }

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
    /// speaker attribution is best-effort and the rows below can be wrong or incomplete.
    /// </summary>
    public string AttributionLimitation { get; } =
        "Character attribution is automatic and best-effort: names, aliases, and the dialogue "
        + "samples below may be wrong, incomplete, or missing. Review them before use.";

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

    /// <summary>Raised on the caller's context once a started analysis has fully settled.</summary>
    public event Action? AnalysisSettled;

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
            NotifyCommands();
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
        if (_analyzing || _importing)
            return;

        IsAnalyzing = true;
        _analysisCancellation = new CancellationTokenSource();
        AnalysisPercent = 0;
        AnalysisStage = "starting worker";
        NotifyCommands();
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
                () => _workflow.Analyze(_analysisCancellation.Token, progress),
                _analysisCancellation.Token).ConfigureAwait(true);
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
        catch (OperationCanceledException) when (_analysisCancellation.IsCancellationRequested)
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
            IsAnalyzing = false;
            _analysisCancellation.Dispose();
            _analysisCancellation = null;
            _marshal(() =>
            {
                NotifyCommands();
                AnalysisSettled?.Invoke();
            });
        }
    }

    /// <summary>Graceful-first cancellation of the running analysis; a no-op when idle.</summary>
    public void CancelAnalysis() => _analysisCancellation?.Cancel();

    private void NotifyCommands() => CommandManager.InvalidateRequerySuggested();

    private void ReplaceRows(ImportResult result)
    {
        Rows.Clear();
        foreach (Chapter chapter in ChapterEdgeRows.Select(result.Chapters))
            Rows.Add(new ChapterRowViewModel(chapter));
        // A fresh import invalidates the previous analysis; the review area empties with it.
        ReplaceReviewRows(_workflow.CurrentAnalysis);
    }

    private void ReplaceReviewRows(AnalysisResult? result)
    {
        ReviewRows.Clear();
        if (result is null)
            return;
        int rank = 1;
        foreach (CharacterReview character in result.Characters)
            ReviewRows.Add(new CharacterReviewRowViewModel(character, rank++));
    }
}
