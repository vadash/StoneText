using System.Collections.ObjectModel;
using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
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

    private bool CanStartConversion
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight
                && !book.IsBookLocked
                && book.HasImport
                && book.Analysis is not null
                && book.Cast.Readiness.Complete;
        }
    }

    /// <summary>
    /// The notice that names the fact that froze the book: empty for an unlocked book, and a loud
    /// failure for a lock kind that has no notice, so a new kind can never render empty text.
    /// </summary>
    internal static string LockNoticeFor(BookLock? bookLock) => bookLock switch
    {
        BookLock.InFlight => "A conversion is running; the book and its cast are frozen.",
        BookLock.Unfinished => "An unfinished conversion exists. Resume it or discard its working data before starting another book; the book and its cast stay frozen.",
        BookLock.Checkpointed => "A conversion checkpoint was written; the book and its cast are frozen.",
        null => "",
        _ => throw new InvalidOperationException($"No lock notice is defined for {bookLock}."),
    };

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
        if (!CanSettleRecovery)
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
        if (!CanSettleRecovery)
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
        BookSnapshot book = _workflow.ReadSnapshot();
        Rows.Clear();
        if (book.Import is { } import)
        {
            foreach (Chapter chapter in ChapterEdgeRows.Select(import.Chapters))
                Rows.Add(new ChapterRowViewModel(chapter, _workflow));
        }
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
        ConversionRecoveryOffer? offer = book.Unfinished;
        RecoveryNoticeText = offer is null ? "" : RecoveryNoticeFor(offer);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsRecoveryOffered)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditInclusion)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionLockedText)));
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
        ConversionStageText = StageTextFor(status, book.ConversionCheckpointed);
        ConversionFailureText = status.Failure is { } failure
            ? FailureTextFor(failure)
            : _conversionFailureOverride;
        int totalWork = status.TotalChunks + status.TotalParts;
        ConversionProgressPercent = totalWork == 0
            ? 0
            : (int)((long)(status.CompletedChunks + status.CompletedParts) * 100 / totalWork);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsConverting)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsBookLocked)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditInclusion)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversionLockedText)));
    }

    /// <summary>
    /// The stage line the screen renders. A run that reached its fallback voices appends how many
    /// chunks they voiced and which roles, so the substitution is never silent; the suffix is
    /// empty for a run that needed none and the line stays exactly as it was.
    /// </summary>
    private static string StageTextFor(ConversionStatus status, bool checkpointed) =>
        StageTextCoreFor(status, checkpointed) + FallbackTextFor(status);

    /// <summary>
    /// Names the fallback share and the roles behind it, because a substituted voice changes what
    /// the listener hears and the run is the only place that fact exists.
    /// </summary>
    private static string FallbackTextFor(ConversionStatus status)
    {
        if (status.FallbackChunks == 0)
            return "";
        string roles = string.Join(", ", status.FallbackRoles);
        return status.FallbackChunks == 1
            ? $" 1 chunk was voiced by its role's fallback voice ({roles})."
            : $" {status.FallbackChunks} chunks were voiced by their roles' fallback voices ({roles}).";
    }

    private static string StageTextCoreFor(ConversionStatus status, bool checkpointed)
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
                if (!checkpointed)
                    return "Conversion cancelled before the checkpoint: nothing was written and the book stays editable.";
                return $"Conversion cancelled: {status.CompletedChunks} of {status.TotalChunks} chunks committed; "
                    + "the conversion is unfinished.";
            case ConversionPhase.Failed:
                string failedStage = Capitalize(status.Failure?.StageLabel ?? status.StageLabel);
                string tail = checkpointed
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

}
