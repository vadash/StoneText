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
internal sealed class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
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
            () => _ = ImportAsync(), () => !_importing && !_workflow.IsAnalysisInFlight && !IsBookLocked);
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
    public bool IsRecoveryOffered => _workflow.UnfinishedConversion is not null;

    /// <summary>True while any valid unfinished conversion exists on disk.</summary>
    public bool HasUnfinishedConversion => _workflow.HasUnfinishedConversion;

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

    private bool CanResume => IsRecoveryOffered && !_workflow.IsConversionInFlight;

    private bool CanDiscard => IsRecoveryOffered && !_workflow.IsConversionInFlight;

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
        !_importing && !_workflow.IsAnalysisInFlight && !IsBookLocked
        && _workflow.CurrentImport is not null
        && !_workflow.AnalysisAttempted;

    /// <summary>
    /// Review edits operate on the live analysis: they gate during import and analysis work,
    /// whenever no successful result is committed (unanalysed, cancelled, failed, or after a
    /// fresh import cleared the review), and once a conversion holds the book.
    /// </summary>
    private bool CanEditReview =>
        !_importing && !_workflow.IsAnalysisInFlight && !IsBookLocked && _workflow.CurrentAnalysis is not null;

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

    public ICommand StartConversionCommand { get; }

    public ICommand CancelConversionCommand { get; }

    /// <summary>True while a conversion attempt owns the speech provider; enables Cancel.</summary>
    public bool IsConverting => _workflow.IsConversionInFlight;

    /// <summary>
    /// The book and its cast are frozen once a conversion exists or is starting: import,
    /// analysis, review, and casting stay unavailable, while progress and status stay readable.
    /// </summary>
    public bool IsBookLocked =>
        _workflow.IsConversionStarted || _workflow.IsConversionInFlight || _workflow.HasUnfinishedConversion;

    private int _conversionProgressPercent;

    /// <summary>Committed chunk share (0-100) for the progress bar; 0 while no chunk is planned.</summary>
    public int ConversionProgressPercent
    {
        get => _conversionProgressPercent;
        private set
        {
            if (_conversionProgressPercent == value) return;
            _conversionProgressPercent = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionProgressPercent)));
        }
    }

    private string _conversionStageText = "";

    /// <summary>The user-visible conversion stage with its committed chunk count and concurrency.</summary>
    public string ConversionStageText
    {
        get => _conversionStageText;
        private set
        {
            if (_conversionStageText == value) return;
            _conversionStageText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionStageText)));
        }
    }

    private string _conversionFailureText = "";

    // Carries a failure that never reached the workflow's typed status, so the visible line
    // survives the settle sync instead of being blanked.
    private string _conversionFailureOverride = "";

    /// <summary>
    /// The visible failure of the settled attempt: its stage, the failing chunk when one is known,
    /// and the reason. Empty when the attempt did not fail, and it stays visible after settling.
    /// </summary>
    public string ConversionFailureText
    {
        get => _conversionFailureText;
        private set
        {
            if (_conversionFailureText == value) return;
            _conversionFailureText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionFailureText)));
        }
    }

    /// <summary>
    /// Raised on the marshal context exactly once when a conversion attempt settles failed, with
    /// the same message as <see cref="ConversionFailureText"/>. Cancellation is its own outcome
    /// and never raises it.
    /// </summary>
    public event Action<string>? ConversionFailed;

    /// <summary>
    /// Set by the view while a window close is draining the conversion: the settlement keeps its
    /// visible line, but no dialog interrupts the close.
    /// </summary>
    public bool SuppressConversionFailures { get; set; }

    private bool CanStartConversion =>
        !_importing && !_workflow.IsAnalysisInFlight
        && !_workflow.IsConversionInFlight && !_workflow.IsConversionStarted
        && !_workflow.HasUnfinishedConversion
        && _workflow.CurrentImport is not null
        && _workflow.CurrentAnalysis is not null
        && _workflow.Readiness.Complete;

    /// <summary>
    /// Freezes the book and runs the bounded synthesis off the workflow. The attempt starts
    /// without a confirmation prompt; a typed failure becomes the visible failure line and one
    /// ConversionFailed event, cancellation keeps its committed chunks and raises nothing, and
    /// the status is re-read once the attempt settles.
    /// </summary>
    public async Task StartConversionAsync()
    {
        if (!CanStartConversion)
            return;
        Casting.StopPreview();
        _conversionFailureOverride = "";
        try
        {
            // Progress<T> captures the dispatcher's context at construction: workflow progress
            // updates land on the UI thread without extra marshalling. The callback only mirrors
            // the workflow's status; the casting screen is rebuilt on the calling context, never
            // from a report.
            var progress = new System.Progress<ConversionProgress>(_ => SyncConversionStatus());
            Task run = _workflow.StartConversionAsync(CancellationToken.None, progress);
            // The workflow freezes the checkpoint synchronously before its first await, so the
            // in-flight state is readable now rather than at the next progress report.
            SyncConversionStatus();
            Casting.RefreshRoles();
            CommandManager.InvalidateRequerySuggested();
            await run.ConfigureAwait(true);
        }
        catch (ConversionFailedException)
        {
            _marshal(() =>
            {
                SyncConversionStatus();
                if (!SuppressConversionFailures && ConversionFailureText.Length > 0)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        catch (OperationCanceledException)
        {
            // Cancellation is its own outcome: the settle sync renders its committed count.
        }
        catch (Exception unexpected)
        {
            _marshal(() =>
            {
                _conversionFailureOverride = $"The conversion failed: {unexpected.Message}";
                SyncConversionStatus();
                if (!SuppressConversionFailures)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        finally
        {
            _marshal(() =>
            {
                SyncConversionStatus();
                SyncRecoveryOffer();
                Casting.RefreshRoles();
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Continues the offered unfinished conversion and fills the chapter and cast surfaces once
    /// the workflow has restored them from the snapshot. The progress, failure, cancellation, and
    /// marshalling behavior mirrors Start: a typed failure becomes the visible line and one
    /// ConversionFailed event, and cancellation is its own outcome.
    /// </summary>
    public async Task ResumeConversionAsync()
    {
        if (!CanResume)
            return;
        Casting.StopPreview();
        _conversionFailureOverride = "";
        try
        {
            var progress = new System.Progress<ConversionProgress>(_ => SyncConversionStatus());
            Task run = _workflow.ResumeConversionAsync(CancellationToken.None, progress);
            // Restoring the snapshot and validating the committed chunks happen synchronously
            // before the first synthesis await, so the recovered book is readable now.
            PopulateRecoveredBook();
            SyncConversionStatus();
            CommandManager.InvalidateRequerySuggested();
            await run.ConfigureAwait(true);
        }
        catch (ConversionFailedException)
        {
            _marshal(() =>
            {
                SyncConversionStatus();
                if (!SuppressConversionFailures && ConversionFailureText.Length > 0)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        catch (OperationCanceledException)
        {
            // Cancellation is its own outcome: the settle sync renders its committed count.
        }
        catch (Exception unexpected)
        {
            _marshal(() =>
            {
                _conversionFailureOverride = $"The resumed conversion failed: {unexpected.Message}";
                SyncConversionStatus();
                if (!SuppressConversionFailures)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        finally
        {
            _marshal(() =>
            {
                SyncConversionStatus();
                SyncRecoveryOffer();
                Casting.RefreshRoles();
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Discards the offered unfinished conversion off the dispatcher. On success the chapter,
    /// review, and casting surfaces clear and the book is unimported and editable again; a delete
    /// failure keeps the offer and its import block and shows the reason.
    /// </summary>
    public async Task DiscardConversionAsync()
    {
        if (!CanDiscard)
            return;
        Casting.StopPreview();
        _conversionFailureOverride = "";
        try
        {
            await Task.Run(() => _workflow.DiscardUnfinishedConversion()).ConfigureAwait(true);
            _marshal(() =>
            {
                Rows.Clear();
                ReviewRows.Clear();
                Casting.ResetForNewImport();
                SyncConversionStatus();
                SyncRecoveryOffer();
                CommandManager.InvalidateRequerySuggested();
            });
        }
        catch (ConversionCleanupException failure)
        {
            _marshal(() =>
            {
                _conversionFailureOverride = failure.Message;
                SyncConversionStatus();
                SyncRecoveryOffer();
                CommandManager.InvalidateRequerySuggested();
            });
        }
        catch (Exception unexpected)
        {
            // The discard command runs as a fire-and-forget task; an unhandled exception would
            // vanish. Keep the offer and surface the reason on the same failure line.
            _marshal(() =>
            {
                _conversionFailureOverride = $"The unfinished conversion could not be discarded: {unexpected.Message}";
                SyncConversionStatus();
                SyncRecoveryOffer();
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    private void PopulateRecoveredBook()
    {
        Rows.Clear();
        if (_workflow.CurrentImport is not null)
        {
            foreach (Chapter chapter in ChapterEdgeRows.Select(_workflow.CurrentImport.Chapters))
                Rows.Add(new ChapterRowViewModel(chapter));
        }
        ReplaceReviewRows(_workflow.CurrentAnalysis);
        Casting.RefreshRoles();
    }

    /// <summary>
    /// Rebuilds the recovery surface from the workflow's current disk offer and publishes every
    /// binding the lock moved. Called at construction and in each start, resume, and discard
    /// finally so the next candidate becomes visible as soon as one settles.
    /// </summary>
    private void SyncRecoveryOffer()
    {
        ConversionRecoveryOffer? offer = _workflow.UnfinishedConversion;
        RecoveryNoticeText = offer is null ? "" : RecoveryNoticeFor(offer);
        ConversionLockedText = offer is null && !_workflow.IsConversionStarted && !_workflow.IsConversionInFlight
            ? ""
            : "An unfinished conversion exists. Resume it or discard its working data before starting another book; the book and its cast stay frozen.";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsRecoveryOffered)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasUnfinishedConversion)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
    }

    private static string RecoveryNoticeFor(ConversionRecoveryOffer offer)
    {
        const string discard = "Discard deletes only this conversion's working data.";
        // A marker-only survivor lost its snapshot, so no book name survives; the conversion
        // identity is then the only name the offer still carries.
        string name = offer.BookFileName.Length > 0
            ? offer.BookFileName
            : offer.BookStem.Length > 0 ? offer.BookStem : offer.ConversionId;
        string head = $"Unfinished conversion: \"{name}\" — ";
        string cleanupProblem = offer.CleanupProblem is { Length: > 0 } problem
            ? "Cleanup could not finish: " + problem + " "
            : "";
        switch (offer.FinalizeState)
        {
            case ConversionFinalizeState.Finalized:
                return head + "finalized; only cleanup remains. " + cleanupProblem
                    + "Resume removes only this conversion's remaining working data, never the final audio or "
                    + "either metadata copy; " + discard;
            case ConversionFinalizeState.Pending:
                return head + $"all {offer.TotalChunks} chunks are committed; finalization is pending. " + cleanupProblem
                    + "Resume writes the missing metadata copy; " + discard;
        }
        if (offer.CommittedChunks >= offer.TotalChunks)
            return head + $"all {offer.TotalChunks} chunks are committed. Resume shows the completed speech state; " + discard;
        return head + $"{offer.CommittedChunks} of {offer.TotalChunks} chunks committed. "
            + "Resume continues only the missing chunks; " + discard;
    }

    private void SyncConversionStatus()
    {
        ConversionStatus status = _workflow.ConversionStatus;
        // A completed conversion no longer has a book: its import, analysis, and cast are gone
        // with the working data, so the surfaces clear instead of showing the finished book.
        if (status.Phase == ConversionPhase.Completed)
        {
            Rows.Clear();
            ReviewRows.Clear();
            Casting.ResetForNewImport();
        }
        ConversionStageText = StageTextFor(status);
        ConversionFailureText = status.Failure is { } failure
            ? FailureTextFor(failure)
            : _conversionFailureOverride;
        int totalWork = status.TotalChunks + status.TotalParts;
        ConversionProgressPercent = totalWork == 0
            ? 0
            : (int)((long)(status.CompletedChunks + status.CompletedParts) * 100 / totalWork);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsConverting)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
    }

    private string StageTextFor(ConversionStatus status)
    {
        switch (status.Phase)
        {
            case ConversionPhase.Idle:
                return "";
            case ConversionPhase.Finalizing:
                return status.TotalParts == 0
                    ? "Finalizing the book: writing both metadata copies."
                    : $"Finalizing the book: {status.CompletedParts} of {status.TotalParts} chapter parts committed; "
                        + "writing both metadata copies.";
            case ConversionPhase.Finalized:
                return status.TotalParts == 0
                    ? "Book finalized: the book has no included speech, so no audio parts were produced. "
                        + "Both metadata copies are committed; cleanup is still pending."
                    : $"Book finalized: {status.CompletedParts} of {status.TotalParts} chapter parts and both metadata copies "
                        + "committed. Cleanup is still pending.";
            case ConversionPhase.Cleaning:
                return "Cleaning up: removing the book's working data.";
            case ConversionPhase.CleanupPending:
                return "Cleanup pending: the book's final audio and both metadata copies are saved, but its working "
                    + "data could not be removed. Resume cleanup or discard the working data before starting another book.";
            case ConversionPhase.Completed:
                return status.TotalParts == 0
                    ? "Book complete: the book has no included speech, so no audio parts were produced; both metadata "
                        + "copies are saved. The working data was removed; import an EPUB to start another book."
                    : $"Book complete: {status.CompletedParts} of {status.TotalParts} chapter parts and both metadata "
                        + "copies saved. The working data was removed; import an EPUB to start another book.";
            case ConversionPhase.Exporting:
                return $"Exporting chapter parts: {status.CompletedParts} of {status.TotalParts} parts committed.";
            case ConversionPhase.Cancelled:
                if (!_workflow.IsConversionStarted)
                    return "Conversion cancelled before the checkpoint: nothing was written and the book stays editable.";
                return $"Conversion cancelled: {status.CompletedChunks} of {status.TotalChunks} chunks committed; "
                    + "the conversion is unfinished.";
            case ConversionPhase.Failed:
                string failedStage = Capitalize(status.Failure?.StageLabel ?? status.StageLabel);
                string tail = _workflow.IsConversionStarted
                    ? "the conversion is unfinished."
                    : "nothing was written and the book stays editable.";
                return $"{failedStage} failed: {status.CompletedChunks} of {status.TotalChunks} chunks committed; {tail}";
            default:
                string label = Capitalize(status.StageLabel);
                if (status.TotalChunks == 0)
                    return label + ".";
                string text = $"{label}: {status.CompletedChunks} of {status.TotalChunks} chunks committed.";
                if (status.Stage == ConversionStage.Synthesis)
                {
                    text += $" {status.EffectiveConcurrency} synthesis request(s) in parallel";
                    text += status.ConcurrencyCapped
                        ? $" (configured {status.RequestedConcurrency}, capped at {status.EffectiveConcurrency})."
                        : ".";
                }
                if (status.TotalParts > 0)
                    text += $" {status.CompletedParts} of {status.TotalParts} chapter parts committed.";
                return text;
        }
    }

    private static string FailureTextFor(ConversionFailure failure)
    {
        string stage = Capitalize(failure.StageLabel);
        var details = new List<string>();
        if (failure.PartFileName is not null)
            details.Add(failure.PartFileName);
        else if (failure.ChunkId is not null)
            details.Add(failure.ChunkId);
        var inside = new List<string>();
        if (failure.ChapterSpineIndex is not null)
            inside.Add($"chapter {failure.ChapterSpineIndex}");
        if (failure.ChunkIndex is not null)
            inside.Add($"index {failure.ChunkIndex}");
        if (failure.Role is not null)
            inside.Add($"role {failure.Role}");
        if (details.Count > 0 && inside.Count > 0)
            details.Add("(" + string.Join(", ", inside) + ")");
        else if (details.Count == 0)
            details.AddRange(inside);
        string reason = failure.Reason ?? "the conversion stopped without a reason";
        return details.Count > 0
            ? $"{stage} failed — {string.Join(" ", details)}: {reason}"
            : $"{stage} failed — {reason}";
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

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
        if (_importing || path is null || IsBookLocked)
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
        if (_workflow.IsAnalysisInFlight || _importing || IsBookLocked)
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
