using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.Conversion;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.ViewModels;

/// <summary>Conversion commands, live progress, and the recovery offer the launch screen shows.</summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    public ICommand StartConversionCommand { get; }

    public ICommand CancelConversionCommand { get; }

    /// <summary>True while a conversion attempt owns the speech provider; enables Cancel.</summary>
    public bool IsConverting => _workflow.ReadSnapshot().ConversionInFlight;

    /// <summary>
    /// The book and its cast are frozen once a conversion exists or is starting: import,
    /// analysis, review, and casting stay unavailable, while progress and status stay readable.
    /// </summary>
    public bool IsBookLocked => _workflow.ReadSnapshot().IsBookLocked;

    /// <summary>
    /// The chapter checkbox binds to this. Inclusion decides what a conversion plans, so it is a
    /// book mutation and the same freeze that closes the book gate closes the control.
    /// </summary>
    public bool CanEditInclusion => !_workflow.ReadSnapshot().IsBookLocked;

    private string _conversionFailureText = "";

    // Production reports arrive on the dispatcher queue serialized before one another; an inline
    // progress bridge can run a report on the reporting thread while the start or settle sync runs
    // on the caller's thread, so the whole status publication must hold one gate.
    private readonly object _conversionStatusGate = new();

    /// <summary>
    /// The visible failure line of the settled attempt, as the conversion status composes it.
    /// Empty when the attempt did not fail, and it stays visible after settling.
    /// </summary>
    public string ConversionFailureText
    {
        get => _conversionFailureText;
        private set => SetConversionFailureText(value, note: true);
    }

    /// <summary>
    /// Publishes the failure line and, when <paramref name="note"/> is true, also appends its
    /// Error row. A cleanup-pending settlement passes false because its run already ends with
    /// the one generic Warning row, while the page line keeps the detailed reason.
    /// </summary>
    private void SetConversionFailureText(string value, bool note)
    {
        if (_conversionFailureText == value) return;
        _conversionFailureText = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionFailureText)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasConversionFailure)));
        if (note)
            NoteFailure(AppScreen.Conversion, value);
    }

    /// <summary>Whether the settled conversion recorded a failure line.</summary>
    public bool HasConversionFailure => _conversionFailureText.Length > 0;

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

    /// <summary>The start gate's verdict; the command never re-derives what an attempt needs.</summary>
    private bool CanStartConversion => _workflow.StartGate(_importing).Allowed;

    /// <summary>
    /// The notice that names the fact that froze the book; the mapping lives on the snapshot, which
    /// also feeds the start gate, so the lock line and the gate cannot disagree.
    /// </summary>
    internal static string LockNoticeFor(BookLock? bookLock) => BookSnapshot.LockNoticeFor(bookLock);

    /// <summary>
    /// Freezes the book and runs the bounded synthesis off the workflow. The attempt starts
    /// without a confirmation prompt; a failure the status records becomes the visible failure
    /// line and one ConversionFailed event, cancellation keeps its committed chunks and raises
    /// nothing, and the status is re-read once the attempt settles.
    /// </summary>
    public async Task StartConversionAsync()
    {
        if (!CanStartConversion)
            return;
        Casting.StopPreview();
        await RunConversionAttemptAsync(
            progress => _workflow.StartConversionAsync(CancellationToken.None, progress),
            () =>
            {
                // The workflow marks its run in flight synchronously before its first await, so
                // the lock is readable now rather than at the next progress report.
                SyncConversionStatus();
                Casting.RefreshRoles();
                CommandManager.InvalidateRequerySuggested();
            }).ConfigureAwait(true);
    }

    /// <summary>
    /// Continues the offered unfinished conversion and fills the chapter and cast surfaces once
    /// the workflow has restored them from the snapshot. The progress, failure, cancellation, and
    /// marshalling behavior mirrors Start: a failure the status records becomes the visible line
    /// and one ConversionFailed event, and cancellation is its own outcome.
    /// </summary>
    public async Task ResumeConversionAsync()
    {
        if (!CanSettleRecovery)
            return;
        Casting.StopPreview();
        await RunConversionAttemptAsync(
            progress => _workflow.ResumeConversionAsync(CancellationToken.None, progress),
            () =>
            {
                // The run is in flight; the restored book is published once recovery preparation
                // lands through the first progress report or the settlement sync.
                SyncConversionStatus();
                CommandManager.InvalidateRequerySuggested();
            },
            recoveredBook: true).ConfigureAwait(true);
    }

    /// <summary>
    /// Runs one conversion attempt and owns the settle skeleton that Start and Resume share: the
    /// dispatcher progress bridge, the failure and cancellation paths, and the final status,
    /// recovery, casting, and requery sync. A typed failure raises only when the status recorded a
    /// line; an unexpected stop raises even when the line is empty, so keep that asymmetry.
    /// </summary>
    /// <param name="start">Starts the workflow attempt with the constructed progress bridge.</param>
    /// <param name="afterStart">
    /// Publishes the state the workflow finalizes synchronously before its first await.
    /// </param>
    private async Task RunConversionAttemptAsync(
        Func<System.Progress<ConversionProgress>, Task> start,
        Action afterStart,
        bool recoveredBook = false)
    {
        bool recoveredPopulated = false;
        void SyncStatus()
        {
            if (!recoveredBook)
            {
                SyncConversionStatus();
                return;
            }
            lock (_conversionStatusGate)
            {
                if (!recoveredPopulated)
                {
                    recoveredPopulated = true;
                    PopulateRecoveredBook();
                }
                SyncConversionStatusCore();
            }
        }

        try
        {
            // Progress<T> captures the dispatcher's context at construction: workflow progress
            // updates land on the UI thread without extra marshalling. The throttle drops chunk
            // ticks inside one interval while always publishing the first report, a stage or total
            // change, and every part fact; the settlement sync always runs after the run ends.
            var throttle = new ConversionProgressThrottle(ConversionProgressInterval);
            var progress = new System.Progress<ConversionProgress>(report =>
            {
                if (throttle.ShouldPublish(report))
                    SyncStatus();
            });
            Task run = start(progress);
            afterStart();
            await run.ConfigureAwait(true);
        }
        catch (ConversionFailedException)
        {
            _marshal(() =>
            {
                SyncStatus();
                if (!SuppressConversionFailures && ConversionFailureText.Length > 0)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        catch (OperationCanceledException)
        {
            // Cancellation is its own outcome: the settle sync renders its committed count.
        }
        catch (Exception)
        {
            _marshal(() =>
            {
                SyncStatus();
                if (!SuppressConversionFailures)
                    ConversionFailed?.Invoke(ConversionFailureText);
            });
        }
        finally
        {
            _marshal(() =>
            {
                SyncStatus();
                SyncRecoveryOffer();
                Casting.RefreshRoles();
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Discards the offered unfinished conversion off the dispatcher. The user confirms first,
    /// because the button sits beside Resume and the delete is irreversible. On success the
    /// chapter, review, and casting surfaces clear and the book is unimported and editable again;
    /// a delete failure keeps the offer and its import block and shows the reason.
    /// </summary>
    public async Task DiscardConversionAsync()
    {
        if (!CanSettleRecovery || !ConfirmDiscard())
            return;
        Casting.StopPreview();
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
        catch (Exception)
        {
            // The discard command runs as a fire-and-forget task; an unhandled exception would
            // vanish. Keep the offer and let the status's failure line surface the reason.
            _marshal(() =>
            {
                SyncConversionStatus();
                SyncRecoveryOffer();
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Asks the user to confirm the irreversible delete, naming the book and what is already
    /// committed. A null hook skips the prompt, so tests and non-UI hosts never open a dialog.
    /// </summary>
    private bool ConfirmDiscard()
    {
        if (_confirmDiscard is null)
            return true;
        if (_workflow.ReadSnapshot().Unfinished is not { } unfinished)
            return true;
        string name = unfinished.BookFileName.Length > 0
            ? unfinished.BookFileName
            : unfinished.BookStem.Length > 0 ? unfinished.BookStem : unfinished.ConversionId;
        string message = $"Discard the unfinished conversion for \"{name}\"?\n\n"
            + $"{unfinished.CommittedChunks} of {unfinished.TotalChunks} chunks are committed. "
            + "This deletes only the conversion's working data and cannot be undone.";
        return _confirmDiscard(message);
    }

    private void PopulateRecoveredBook()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        RebuildChapterRows(book);
        ReplaceReviewRows(book.Analysis);
        Casting.RefreshRoles();
    }

    /// <summary>
    /// Rebuilds the recovery surface from the workflow's current disk offer and publishes every
    /// binding the lock moved. Called at construction and in each start, resume, and discard
    /// finally so the next candidate becomes visible as soon as one settles.
    /// </summary>
    private void SyncRecoveryOffer()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        RecoveryNoticeText = book.Unfinished?.Offer.Notice ?? "";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsRecoveryOffered)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditInclusion)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditReview)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionLockedText)));
        SyncShellStatus();
    }

    // The conversion phase, milestone quarter, fallback count, and exported-part count already
    // noted to the dock, so a progress report appends a row only when one of them moved.
    private ConversionPhase _activityPhase = ConversionPhase.Idle;

    private int _activityMilestone = -1;

    private int _activityFallbacks;

    private int _activityPartsNoted;

    private int _activityFallbackSwitches;

    private int _activityFallbackRecoveries;

    private int _activityAuditKept;

    private int _activityPopKept;

    // Chunk commits arrive continuously; each visible sync is bounded to this interval, while
    // stage changes, part facts, and the settlement always publish.
    private static readonly TimeSpan ConversionProgressInterval = TimeSpan.FromMilliseconds(150);

    private void SyncConversionStatus()
    {
        lock (_conversionStatusGate)
            SyncConversionStatusCore();
    }

    private void SyncConversionStatusCore()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        ConversionStatus status = book.Conversion;
        // A completed conversion no longer has a book: its import, analysis, and cast are gone
        // with the working data, so the surfaces clear instead of showing the finished book.
        if (status.Phase == ConversionPhase.Completed)
        {
            Rows.Clear();
            ReviewRows.Clear();
            Casting.ResetForNewImport();
        }
        // The cleanup-pending settlement already ends the run with its one Warning row. The page
        // line keeps the detailed reason, which may name a path, so it must not become an Error row.
        SetConversionFailureText(status.FailureText, note: status.Phase != ConversionPhase.CleanupPending);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsConverting)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditInclusion)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditReview)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionLockedText)));
        SyncShellStatus();
        ConversionStatus captured = status;
        _marshal(() => NoteConversionActivity(captured));
    }

    /// <summary>
    /// Notes one conversion row per moved fact: the run start with its planned counts, one row per
    /// exported chapter part, a phase entry, a synthesis or export milestone quarter, a fallback
    /// substitution, and the terminal settlement. A failed run's reason and one error row already
    /// ride ConversionFailureText through NoteFailure, so the settlement here closes the run with
    /// counts only and never repeats the reason. The header and progress track mirror the live
    /// status, both clear once the run settles, and a completed run hands its resolved output folder
    /// to the receipt, which names it until the next conversion begins.
    /// </summary>
    private void NoteConversionActivity(ConversionStatus status)
    {
        bool live = status.LiveText.Length > 0;
        bool terminalTransition = status.Phase != _activityPhase
            && status.Phase is ConversionPhase.CleanupPending or ConversionPhase.Completed
                or ConversionPhase.Failed or ConversionPhase.Cancelled;
        if ((live || terminalTransition) && Activity.CurrentRun?.Scope != StoneText.App.Activity.ActivityScope.Conversion)
        {
            Activity.BeginRun(StoneText.App.Activity.ActivityScope.Conversion, "Conversion");
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Note,
                StoneText.App.Activity.ActivityScope.Conversion,
                status.TotalChunks > 0 || status.TotalParts > 0
                    ? $"Conversion started — {status.TotalChunks} chunks in {status.TotalParts} chapter parts."
                    : "Conversion started.");
            _activityPartsNoted = 0;
            // A new run starts from its own tally, so the previous run's fallback count must not
            // swallow the first substitution this one makes.
            _activityFallbacks = 0;
            _activityFallbackSwitches = 0;
            _activityFallbackRecoveries = 0;
            _activityAuditKept = 0;
            _activityPopKept = 0;
        }
        if (Activity.CurrentRun?.Scope == StoneText.App.Activity.ActivityScope.Conversion)
        {
            NoteFallbackChanges(status);
            NoteAuditKept(status);
            NotePopKept(status);
            NoteCompletedParts(status);
        }
        if (status.Phase != _activityPhase)
            NoteConversionPhase(status);
        else if (status.Phase == ConversionPhase.Synthesizing)
            NoteSynthesisMilestone(status);
        else if (status.Phase == ConversionPhase.Exporting)
            NoteExportMilestone(status);
        if (status is { Phase: ConversionPhase.Completed, OutputFolder: { Length: > 0 } outputFolder })
            Activity.ShowReceipt(outputFolder);
        Activity.StateText = status.LiveText;
        if (live && Activity.CurrentRun?.Scope == StoneText.App.Activity.ActivityScope.Conversion)
            Activity.SetProgress(ConversionPercent(status), status.LiveStageLabel);
    }

    /// <summary>
    /// Coalesces the conversion's per-chunk progress reports: the first report, a stage change, a
    /// part or total change, and one report per interval publish; the settlement sync catches the
    /// rest. Safe when inline progress reports arrive from more than one thread.
    /// </summary>
    private sealed class ConversionProgressThrottle(TimeSpan interval)
    {
        private readonly object _gate = new();
        private readonly long _intervalTicks = (long)(interval.TotalSeconds * Stopwatch.Frequency);
        private bool _published;
        private long _lastTicks;
        private string? _stage;
        private int _completedParts;
        private int _totalChunks;
        private int _totalParts;

        internal bool ShouldPublish(ConversionProgress progress)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_published
                    && progress.Stage == _stage
                    && progress.CompletedParts == _completedParts
                    && progress.TotalChunks == _totalChunks
                    && progress.TotalParts == _totalParts
                    && now - _lastTicks < _intervalTicks)
                {
                    return false;
                }
                _published = true;
                _lastTicks = now;
                _stage = progress.Stage;
                _completedParts = progress.CompletedParts;
                _totalChunks = progress.TotalChunks;
                _totalParts = progress.TotalParts;
                return true;
            }
        }
    }

    /// <summary>
    /// Notes the exported-part facts this sync has not noted yet. The workflow appends one fact per
    /// part the current attempt exported and never repeats a file, so the counter keeps a repeated
    /// sync silent without re-reading names.
    /// </summary>
    private void NoteCompletedParts(ConversionStatus status)
    {
        while (_activityPartsNoted < status.CompletedPartFacts.Count)
        {
            ConversionPartFact part = status.CompletedPartFacts[_activityPartsNoted++];
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Note,
                StoneText.App.Activity.ActivityScope.Conversion,
                $"Chapter {part.ChapterOrdinal} part {part.PartIndex + 1} of {part.PartCount} exported — "
                    + $"{part.ChunkCount} synthesis chunks.");
        }
    }

    private static int ConversionPercent(ConversionStatus status)
    {
        int totalWork = status.TotalChunks + status.TotalParts;
        return totalWork == 0
            ? 0
            : (int)((long)(status.CompletedChunks + status.CompletedParts) * 100 / totalWork);
    }

    private void NoteConversionPhase(ConversionStatus status)
    {
        _activityPhase = status.Phase;
        _activityMilestone = -1;
        if (status.Phase is ConversionPhase.CleanupPending or ConversionPhase.Completed
            or ConversionPhase.Failed or ConversionPhase.Cancelled)
            NoteFallbackSummary(status);
        switch (status.Phase)
        {
            case ConversionPhase.Synthesizing:
                // The run start already named this phase and its planned counts.
                break;
            case ConversionPhase.Exporting:
                Activity.Note(
                    StoneText.App.Activity.ActivityKind.Note,
                    StoneText.App.Activity.ActivityScope.Conversion,
                    $"Exporting chapter parts: {status.CompletedParts} of {status.TotalParts} committed.");
                break;
            case ConversionPhase.Finalizing:
                Activity.Note(
                    StoneText.App.Activity.ActivityKind.Note,
                    StoneText.App.Activity.ActivityScope.Conversion,
                    "Finalizing the book: writing both metadata copies.");
                break;
            case ConversionPhase.Finalized:
                Activity.Note(
                    StoneText.App.Activity.ActivityKind.Note,
                    StoneText.App.Activity.ActivityScope.Conversion,
                    $"Book finalized: {status.CompletedParts} of {status.TotalParts} chapter parts committed.");
                break;
            case ConversionPhase.Cleaning:
                Activity.Note(
                    StoneText.App.Activity.ActivityKind.Note,
                    StoneText.App.Activity.ActivityScope.Conversion,
                    "Cleaning up the working data.");
                break;
            case ConversionPhase.CleanupPending:
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Warning,
                    "The working data could not be removed; the unfinished conversion stays offered.");
                break;
            case ConversionPhase.Completed:
                string completion =
                    $"Book complete: {status.CompletedParts} of {status.TotalParts} chapter parts saved.";
                if (status.FallbackChunks > 0)
                {
                    completion += status.FallbackChunks == 1
                        ? " 1 chunk was voiced by its role's fallback voice."
                        : $" {status.FallbackChunks} chunks were voiced by their roles' fallback voices.";
                }
                if (status.AuditKeptChunks.Count > 0)
                {
                    completion += status.AuditKeptChunks.Count == 1
                        ? " 1 chunk kept its lowest-WER take after synthesis verification failed."
                        : $" {status.AuditKeptChunks.Count} chunks kept their lowest-WER take after synthesis verification failed.";
                }
                if (status.PopKeptChunks.Count > 0)
                {
                    completion += status.PopKeptChunks.Count == 1
                        ? " 1 chunk kept its best playable attempt, which still carried a defect."
                        : $" {status.PopKeptChunks.Count} chunks kept their best playable attempt, which still carried a defect.";
                }
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    completion);
                break;
            case ConversionPhase.Failed:
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    $"The conversion ended after {status.CompletedChunks} of {status.TotalChunks} chunks.");
                break;
            case ConversionPhase.Cancelled:
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    $"Conversion cancelled after {status.CompletedChunks} of {status.TotalChunks} chunks.");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Notes each role's fallback switch as a Warning that names the role and the fallback voice,
    /// and each recovery as a Note. The status appends every transition once, so the counter keeps
    /// a repeated sync silent without re-reading the log.
    /// </summary>
    private void NoteFallbackChanges(ConversionStatus status)
    {
        while (_activityFallbackSwitches < status.FallbackSwitches.Count)
        {
            ConversionFallbackSwitch change = status.FallbackSwitches[_activityFallbackSwitches++];
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Warning,
                StoneText.App.Activity.ActivityScope.Conversion,
                $"Role {change.Role} switched to fallback voice {change.VoiceId} ({change.Provider}).");
        }
        while (_activityFallbackRecoveries < status.FallbackRecoveries.Count)
        {
            string role = status.FallbackRecoveries[_activityFallbackRecoveries++];
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Note,
                StoneText.App.Activity.ActivityScope.Conversion,
                $"Role {role} recovered and returned to its assigned voice.");
        }
    }

    /// <summary>
    /// Notes each chunk whose every audited take failed verification as a Warning naming its
    /// chapter and chunk, so the garbled passage the listener will hear is never silent.
    /// </summary>
    private void NoteAuditKept(ConversionStatus status)
    {
        while (_activityAuditKept < status.AuditKeptChunks.Count)
        {
            string label = status.AuditKeptChunks[_activityAuditKept++];
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Warning,
                StoneText.App.Activity.ActivityScope.Conversion,
                $"Synthesis verification kept the lowest-WER take for {label} after every audited take failed.");
        }
    }

    /// <summary>
    /// Notes each chunk that kept its best playable defective take as a Warning naming the chunk,
    /// so a pop or quality defect the listener will hear is never silent.
    /// </summary>
    private void NotePopKept(ConversionStatus status)
    {
        while (_activityPopKept < status.PopKeptChunks.Count)
        {
            string label = status.PopKeptChunks[_activityPopKept++];
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Warning,
                StoneText.App.Activity.ActivityScope.Conversion,
                $"Chunk {label} kept its best playable attempt, which still carried a quality defect.");
        }
    }

    /// <summary>
    /// Notes the run's fallback use once, as the run settles, with the report's final count. The
    /// live status counts each substituted chunk as it happens, so a live row would write one row
    /// per chunk and never carry the total.
    /// </summary>
    private void NoteFallbackSummary(ConversionStatus status)
    {
        if (status.FallbackChunks <= _activityFallbacks)
            return;
        _activityFallbacks = status.FallbackChunks;
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Warning,
            StoneText.App.Activity.ActivityScope.Conversion,
            $"Fallback voices covered {status.FallbackChunks} {(status.FallbackChunks == 1 ? "chunk" : "chunks")}.");
    }

    private void NoteSynthesisMilestone(ConversionStatus status)
    {
        int milestone = MilestoneQuarter(status.CompletedChunks, status.TotalChunks);
        // Only announcement-worthy quarters note, and each quarter notes once per run: the phase
        // switch to Exporting resets the counter for the part milestones below.
        if (milestone is not (1 or 2 or 3) || milestone <= _activityMilestone)
            return;
        _activityMilestone = milestone;
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Conversion,
            $"Synthesis reached {status.CompletedChunks} of {status.TotalChunks} chunks.");
    }

    private void NoteExportMilestone(ConversionStatus status)
    {
        int milestone = MilestoneQuarter(status.CompletedParts, status.TotalParts);
        if (milestone is not (1 or 2 or 3) || milestone <= _activityMilestone)
            return;
        _activityMilestone = milestone;
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Conversion,
            $"Exported {status.CompletedParts} of {status.TotalParts} chapter parts.");
    }
    private static int MilestoneQuarter(int completed, int total) =>
        total <= 0 ? 0 : completed * 4 / total;
}
