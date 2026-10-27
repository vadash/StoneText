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
/// explicit rename/merge commands over selected rows, the casting picker, and the conversion
/// start/cancel with its stage, progress, failure, and unfinished-conversion lock.
/// Import, analysis, and conversion work runs off the dispatcher; rows and failure messages are
/// marshalled back to the caller's context.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly BookWorkflow _workflow;
    private readonly Action<Action> _marshal;
    private bool _importing;
    private ConversionWorkspace.AnalysisRunScope? _analysisRun;

    public MainWindowViewModel(BookWorkflow workflow, IEdgeSpeechProvider edgeProvider, Action<Action> marshal)
    {
        _workflow = workflow;
        _marshal = marshal;
        Casting = new CastingViewModel(workflow, edgeProvider, marshal, new MediaPlayerPreviewPlayer());
        ImportCommand = new RelayCommand(
            () => _ = ImportAsync(), () => !_importing && CanImport);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => CanAnalyze);
        CancelAnalysisCommand = new RelayCommand(() => _workflow.CancelAnalysis(), () => IsAnalyzing);
        RenameCommand = new RelayCommand(RenameSelected, parameter => CanEditReview && SelectedRows(parameter).Count() == 1);
        MergeCommand = new RelayCommand(MergeSelected, parameter => CanEditReview && SelectedRows(parameter).Count() >= 2);
        StartConversionCommand = new RelayCommand(() => _ = StartConversionAsync(), () => CanStartConversion);
        CancelConversionCommand = new RelayCommand(() => _workflow.CancelConversion(), () => IsConverting);
        ResumeConversionCommand = new RelayCommand(() => _ = ResumeConversionAsync(), () => CanResume);
        DiscardConversionCommand = new RelayCommand(() => _ = DiscardConversionAsync(), () => CanDiscard);
        SyncRecoveryOffer();
    }

    /// <summary>Continues the offered unfinished conversion; enabled outside a run.</summary>
    public ICommand ResumeConversionCommand { get; }

    /// <summary>Deletes the offered unfinished conversion's work tree; enabled outside a run.</summary>
    public ICommand DiscardConversionCommand { get; }

    /// <summary>True while a valid unfinished conversion is offered on launch.</summary>
    public bool IsRecoveryOffered => _workflow.ReadSnapshot().Unfinished is not null;

    /// <summary>True while any valid unfinished conversion exists on disk.</summary>
    public bool HasUnfinishedConversion => _workflow.ReadSnapshot().Unfinished is not null;

    private string _recoveryNoticeText = "";

    /// <summary>
    /// The offer line: the frozen book name and the committed and total chunk counts, plus what
    /// Resume and Discard each do. Empty when nothing is offered.
    /// </summary>
    public string RecoveryNoticeText
    {
        get => _recoveryNoticeText;
        private set
        {
            if (_recoveryNoticeText == value) return;
            _recoveryNoticeText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(RecoveryNoticeText)));
        }
    }

    private string _conversionLockedText = "";

    /// <summary>
    /// The frozen-book line. While a valid unfinished conversion is offered it names Resume and
    /// Discard, because both are the only ways out of the lock.
    /// </summary>
    public string ConversionLockedText
    {
        get => _conversionLockedText;
        private set
        {
            if (_conversionLockedText == value) return;
            _conversionLockedText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionLockedText)));
        }
    }

    private bool CanResume => _workflow.ReadSnapshot() is { Unfinished: not null, ConversionInFlight: false };

    private bool CanDiscard => _workflow.ReadSnapshot() is { Unfinished: not null, ConversionInFlight: false };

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
    private bool CanImport
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight && !book.IsBookLocked;
        }
    }

    private bool CanAnalyze
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight && !book.IsBookLocked
                && book.HasImport
                && !book.AnalysisAttempted;
        }
    }

    /// <summary>
    /// Review edits operate on the live analysis: they gate during import and analysis work,
    /// whenever no successful result is committed (unanalysed, cancelled, failed, or after a
    /// fresh import cleared the review), and once a conversion holds the book.
    /// </summary>
    private bool CanEditReview
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight && !book.IsBookLocked && book.Analysis is not null;
        }
    }

    public ObservableCollection<ChapterRowViewModel> Rows { get; } = [];

    public ObservableCollection<CharacterReviewRowViewModel> ReviewRows { get; } = [];

    public ICommand ImportCommand { get; }

    public ICommand AnalyzeCommand { get; }

    public ICommand CancelAnalysisCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand MergeCommand { get; }

    /// <summary>True while an analysis run owns the worker; gates Analyze and enables Cancel.</summary>
    public bool IsAnalyzing => _workflow.ReadSnapshot().AnalysisInFlight;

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
}
