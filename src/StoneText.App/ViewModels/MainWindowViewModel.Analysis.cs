using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.ViewModels;

/// <summary>Analysis progress, import, and the explicit review edits over the selected rows.</summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    // The worker stage already noted to the Activity dock, so only a stage change appends a
    // row instead of one per progress tick.
    private string _analysisActivityStage = "";

    private string _analysisStage = "";

    // The one-second header clock, the run's start, the worker pid the analyzer reported, and
    // whether the header owns those segments right now.
    private System.Windows.Threading.DispatcherTimer? _analysisHeaderTimer;
    private DateTimeOffset _analysisStartedAt;
    private int? _workerProcessId;
    private bool _analysisHeaderActive;

    /// <summary>
    /// The attribution limitation, stated plainly next to the review it qualifies: BookNLP's
    /// speaker attribution is best-effort, the rows below can be wrong or incomplete, a rename
    /// moves the display name only, and a merged row cannot be split back apart.
    /// </summary>
    public string AttributionLimitation { get; } =
        "Character attribution is automatic and best-effort: names, aliases, and the dialogue "
        + "samples below may be wrong, incomplete, or missing. Review them before use. Renaming "
        + "changes the display name only, and a merged row cannot be split apart.";

    /// <summary>The worker's current phase label; the dock's live state names it as it moves.</summary>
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

    private string _bookFailureText = "";

    /// <summary>
    /// The one non-modal Book failure line: a refusal naming the gate that held, a failed import's
    /// message, or a failed analysis's message. Empty means no line. It lives in the window, so an
    /// import or analysis never opens a dialog and a stale line never outlives its attempt.
    /// </summary>
    public string BookFailureText
    {
        get => _bookFailureText;
        private set => SetBookFailureText(value, noteLatest: true);
    }

    /// <summary>Whether the Book failure line shows.</summary>
    public bool HasBookFailure => _bookFailureText.Length > 0;

    /// <summary>
    /// Sets the Book line and raises both of its bindings. A non-empty line is the latest failure
    /// unless the caller says otherwise, which is how a cancellation stays visible without
    /// counting as a failure.
    /// </summary>
    private void SetBookFailureText(string value, bool noteLatest)
    {
        if (_bookFailureText != value)
        {
            _bookFailureText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(BookFailureText)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasBookFailure)));
        }
        if (noteLatest)
            NoteFailure(AppScreen.Book, value);
    }

    private string? _stagedImportPath;

    /// <summary>
    /// True while the Replace bar names a staged EPUB: an import request against a book that
    /// already holds analysis or a cast waits for Replace instead of clearing that work.
    /// </summary>
    public bool IsReplaceStaged => _stagedImportPath is not null;

    private string _replaceBarText = "";

    /// <summary>
    /// The bar's one line, naming the live book and the staged file. Empty while nothing is staged.
    /// </summary>
    public string ReplaceBarText
    {
        get => _replaceBarText;
        private set
        {
            if (_replaceBarText == value) return;
            _replaceBarText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ReplaceBarText)));
        }
    }

    /// <summary>
    /// Stages the bar for the requested path and leaves the book untouched. A request while the
    /// bar stands replaces the staged path and its name, so the last request is the one Replace runs.
    /// </summary>
    private void StageReplace(BookSnapshot book, string path)
    {
        string liveName = book.Import?.OriginalFileName ?? "";
        string stagedName = Path.GetFileName(path);
        _stagedImportPath = path;
        ReplaceBarText = $"Replace \"{liveName}\" with \"{stagedName}\"? "
            + $"Replacing clears the analysis and cast of \"{liveName}\".";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsReplaceStaged)));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Drops the bar and keeps the live book and any failure line exactly as they stand.</summary>
    private void DismissReplace()
    {
        if (_stagedImportPath is null)
            return;
        _stagedImportPath = null;
        ReplaceBarText = "";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsReplaceStaged)));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Runs the staged import, the one path that clears the bar's work. The gate is re-checked
    /// against the book as it stands now: a gate that closed since staging is refused on the
    /// failure line and the bar stays. The bar clears only when the import succeeded, which is an
    /// empty failure line after the attempt.
    /// </summary>
    internal async Task ReplaceAsync()
    {
        if (_stagedImportPath is not { } path)
            return;
        if (ImportRefusalFor(_workflow.ReadSnapshot(), _importing) is { } refusal)
        {
            BookFailureText = refusal;
            return;
        }
        await ImportPathAsync(path).ConfigureAwait(true);
        if (!HasBookFailure)
            DismissReplace();
    }

    public async Task ImportAsync()
    {
        if (_importing || PickEpubPath is null)
            return;
        await RequestImportAsync(PickEpubPath()).ConfigureAwait(true);
    }

    /// <summary>
    /// The one import entry for the Import button and for a dropped file. A null path is a
    /// cancelled picker and changes nothing. Otherwise the gate is re-checked here so a refused
    /// request says which fact held and leaves the book untouched. The staging decision also lives
    /// here, because both entries arrive at this one method: a book that already holds analysis or
    /// a cast stages the Replace bar instead of importing, so neither entry can clear work the
    /// other would keep.
    /// </summary>
    public async Task RequestImportAsync(string? path)
    {
        if (path is null)
            return;
        BookSnapshot book = _workflow.ReadSnapshot();
        if (ImportRefusalFor(book, _importing) is { } refusal)
        {
            BookFailureText = refusal;
            return;
        }
        if (ImportStagesReplace(book))
        {
            StageReplace(book, path);
            return;
        }
        await ImportPathAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// A file drop is an Import, except on the Voice screen, where it is voice ingress: the
    /// Voice gate holds one or more chapter audio files in drop order and refuses the rest with
    /// the allow-list line. The payload is refused by kind before the gate, because a wrong drop
    /// is a request error rather than a Book state, then the single entry runs the import.
    /// </summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        if (IsVoiceActive)
        {
            DropVoice(paths);
            return;
        }
        ShowScreen(AppScreen.Book);
        if (paths.Count == 0)
            return;
        if (paths.Count > 1)
        {
            BookFailureText = "Drop one EPUB file at a time.";
            return;
        }
        string path = paths[0];
        if (!string.Equals(Path.GetExtension(path), ".epub", StringComparison.OrdinalIgnoreCase))
        {
            BookFailureText = "Drop an EPUB file; other files cannot be imported.";
            return;
        }
        await RequestImportAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// Runs the import for the picked EPUB path now; null is a cancelled pick. Import work runs
    /// off the dispatcher; rows and failures are marshalled back to the dispatcher.
    /// </summary>
    public async Task ImportPathAsync(string? path)
    {
        if (path is null || !CanImport)
            return;

        BookFailureText = "";
        _importing = true;
        try
        {
            await Task.Run(() => _workflow.Import(path)).ConfigureAwait(true);
            _marshal(() =>
            {
                EmitImportActivity(_workflow.ReadSnapshot());
                ReplaceRows(_workflow.ReadSnapshot());
                ResetCarryOverScreenSwitch();
                RaiseCarryOverState();
            });
        }
        catch (ImportFailedException failure)
        {
            _marshal(() => BookFailureText = failure.Message);
        }
        catch (Exception unexpected)
        {
            Log.Error(unexpected, "Import failed for {Path}.", path);
            _marshal(() => BookFailureText = $"Import failed: {unexpected.Message}");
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
        _analysisActivityStage = "";
        AnalysisStage = "starting worker";
        Activity.BeginRun(StoneText.App.Activity.ActivityScope.Book, "Analysis");
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Book,
            $"Analysis started with the {(SelectedAttributionSource == AttributionSource.Online ? "online" : "local")} model.");
        Activity.StateText = "starting worker";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAnalyzing)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditReview)));
        CommandManager.InvalidateRequerySuggested();
        _analysisStartedAt = _clock();
        _workerProcessId = null;
        _analysisHeaderActive = true;
        _analysisHeaderTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _analysisHeaderTimer.Tick += (_, _) => UpdateAnalysisHeader();
        _analysisHeaderTimer.Start();
        UpdateAnalysisHeader();
        var analysisProgress = new MarshalledProgress<WorkerProtocol.AnalysisProgress>(_marshal, update =>
        {
            AnalysisStage = update.Stage;
            if (update.Stage != _analysisActivityStage)
            {
                _analysisActivityStage = update.Stage;
                Activity.Note(
                    StoneText.App.Activity.ActivityKind.Note,
                    StoneText.App.Activity.ActivityScope.Book,
                    $"Analysis stage: {update.Stage}.");
            }
            Activity.StateText = update.Stage;
        });
        try
        {
            AnalysisResult result = SelectedAttributionSource == AttributionSource.Online
                ? await Task.Run(
                    () => RunOnline(analysisProgress, _analysisRun.Token),
                    CancellationToken.None).ConfigureAwait(true)
                : await Task.Run(
                    () => _workflow.Analyze(
                        progress: analysisProgress,
                        workerStarted: pid => _marshal(() =>
                        {
                            if (!_analysisHeaderActive)
                                return;
                            _workerProcessId = pid;
                            UpdateAnalysisHeader();
                        }),
                        cancellationToken: _analysisRun.Token),
                    CancellationToken.None).ConfigureAwait(true);
            _marshal(() =>
            {
                AnalysisStage = "complete";
                NoteFailedBlocks(result);
                EmitAnalysisCompletion(result, _clock() - _analysisStartedAt);
                ReplaceReviewRows(result);
                AfterCarryOverAnalysis();
                if (ActiveScreen == AppScreen.Book)
                    ShowScreen(AppScreen.Review);
            });
        }
        catch (AnalysisFailedException failure)
        {
            _marshal(() =>
            {
                SetBookFailureText(failure.Message, noteLatest: failure.Kind != AnalysisFailureKind.Cancelled);
                // The error row above is the run's last fact on a failure; a cancellation closes
                // with its own line instead, because it never counted as a failure.
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    failure.Kind == AnalysisFailureKind.Cancelled
                        ? "Analysis ended after cancellation."
                        : "Analysis ended without a committed result.");
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke(failure.Message);
            });
        }
        catch (OperationCanceledException) when (_analysisRun.IsCancellationRequested)
        {
            // Cancellation before the workflow started still reads as a visible cancellation.
            _marshal(() =>
            {
                SetBookFailureText("Analysis was cancelled; no result was committed.", noteLatest: false);
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    "Analysis ended without a committed result.");
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke("Analysis was cancelled; no result was committed.");
            });
        }
        catch (Exception unexpected)
        {
            Log.Error(
                unexpected,
                "Analysis failed for {Source} over conversion {ConversionId}.",
                SelectedAttributionSource,
                book.Import?.ConversionId ?? "");
            _marshal(() =>
            {
                BookFailureText = $"Analysis failed: {unexpected.Message}";
                Activity.EndRun(
                    StoneText.App.Activity.ActivityKind.Note,
                    "Analysis ended without a committed result.");
                if (!SuppressAnalysisFailures)
                    AnalysisFailed?.Invoke($"Analysis failed: {unexpected.Message}");
            });
        }
        finally
        {
            _analysisHeaderTimer?.Stop();
            _analysisHeaderTimer = null;
            _analysisHeaderActive = false;
            _workerProcessId = null;
            _analysisRun.Dispose();
            _marshal(() =>
            {
                // The run settled in Dispose; publish the flight change to the bindings and
                // requery the gates it moved.
                Activity.StateText = "";
                Activity.ElapsedText = "";
                Activity.WorkerLoadText = "";
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAnalyzing)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditReview)));
                CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    /// <summary>
    /// Refreshes the analysis header segments: the elapsed clock always, and the worker load
    /// only while a probe and a reported worker pid exist. A null sample clears the load so an
    /// exited or unreadable worker leaves no stale reading. It never touches the run's progress,
    /// because the opaque phase has no percentage to show.
    /// </summary>
    internal void UpdateAnalysisHeader()
    {
        if (!_analysisHeaderActive)
            return;
        Activity.ElapsedText = "· " + FormatElapsed(_clock() - _analysisStartedAt);
        if (_workerLoadProbe is null || _workerProcessId is not { } processId)
            return;
        WorkerLoadSample? sample = _workerLoadProbe(processId);
        Activity.WorkerLoadText = sample is { } value ? FormatWorkerLoad(value) : "";
    }

    /// <summary>Formats m:ss below one hour and h:mm:ss at or above it, floored at zero.</summary>
    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
    }

    /// <summary>
    /// Formats the gauge as RAM and CPU percent of one core. Memory reads as one decimal of a
    /// gigabyte at or above 1 GiB and as whole megabytes below it, in invariant culture.
    /// </summary>
    private static string FormatWorkerLoad(WorkerLoadSample sample)
    {
        const long Gigabyte = 1L << 30;
        const long Megabyte = 1L << 20;
        string ram = sample.PrivateBytes >= Gigabyte
            ? FormattableString.Invariant($"{sample.PrivateBytes / (double)Gigabyte:0.0} GB")
            : sample.PrivateBytes >= Megabyte
                ? $"{sample.PrivateBytes / Megabyte} MB"
                : "0 MB";
        return FormattableString.Invariant($"· RAM {ram} · CPU {sample.CpuPercent:0}%");
    }

    /// <summary>
    /// Notes the completed import: a divider for the new book when a history already stands, then
    /// the run and its chapter-count fact. Failures never reach here; they ride NoteFailure only,
    /// so a refused import is one error row, never two.
    /// </summary>
    private void EmitImportActivity(BookSnapshot book)
    {
        string name = book.Import?.OriginalFileName ?? "book.epub";
        if (Activity.HasGroups)
            Activity.Divider(name);
        Activity.BeginRun(
            StoneText.App.Activity.ActivityScope.Book,
            $"Import {name}");
        int chapters = book.Chapters.Count;
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Book,
            $"Imported \"{name}\" with {chapters} {(chapters == 1 ? "chapter" : "chapters")}.");
        Activity.EndRun(
            StoneText.App.Activity.ActivityKind.Note,
            "Import finished.");
    }

    /// <summary>
    /// Notes the one warning naming every contained Stage 1 block by chapter and block, so a
    /// successful run still says what it could not analyze. It names no file path, stack, or
    /// internal stage id.
    /// </summary>
    private void NoteFailedBlocks(AnalysisResult result)
    {
        int count = result.FailedBlocks.Count;
        if (count == 0)
            return;
        string blocks = string.Join(
            ", ",
            result.FailedBlocks.Select(block =>
                $"chapter {block.SpineIndex + 1} block {block.BlockIndex + 1}"));
        NoteWarning(
            AppScreen.Book,
            $"{count} {(count == 1 ? "block" : "blocks")} could not be analyzed ({blocks}); the rest of the book was analyzed.");
    }

    /// <summary>
    /// Closes the analysis run with its character and chapter counts and its elapsed duration.
    /// The duration names no percentage and the counts name no ids.
    /// </summary>
    private void EmitAnalysisCompletion(AnalysisResult result, TimeSpan elapsed)
    {
        int characters = result.Characters.Count;
        int chapters = _workflow.ReadSnapshot().Chapters.Count;
        Activity.EndRun(
            StoneText.App.Activity.ActivityKind.Note,
            $"Analysis finished: {characters} {(characters == 1 ? "character" : "characters")} across {chapters} {(chapters == 1 ? "chapter" : "chapters")} in {DurationText(elapsed)}.");
    }

    private static string DurationText(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 60
            ? $"{elapsed.TotalSeconds:0.0} seconds"
            : $"{(int)elapsed.TotalMinutes} min {(int)elapsed.Seconds} s";

    /// <summary>
    /// Runs the update on the owning context first, before the worker reaches its next report,
    /// so a stage note always lands before the completion note that follows it. The production
    /// marshal is the dispatcher's post, so order matches the old behavior; tests pass an inline
    /// marshal, so the order is exact, not raced.
    /// </summary>
    private sealed class MarshalledProgress<T>(Action<Action> marshal, Action<T> update) : IProgress<T>
    {
        public void Report(T value) => marshal(() => update(value));
    }

    private AnalysisResult RunOnline(
        IProgress<WorkerProtocol.AnalysisProgress> progress, CancellationToken cancellationToken)
    {
        if (_createOnlineRunner?.Invoke() is not { } runner)
        {
            var failure = new AnalysisFailedException(
                "Online analysis needs one LLM entry in " + Path.Combine(_document.AppDirectory, OnlineEntry.FileName) + ".",
                AnalysisFailureKind.WorkerReported);
            // The workflow never sees this guard, so the layer that created it owns the log.
            Log.Error(failure, "Online analysis is not configured with an LLM entry.");
            throw failure;
        }
        return _workflow.AnalyzeOnline(
            runner,
            new OnlineAnalysisOptions(
                _document.AppDirectory,
                Math.Clamp(_document.Current.LlmConcurrency, 1, 8),
                OnlineStreamingEnabled),
            progress,
            cancellationToken);
    }

    /// <summary>
    /// Commits the single selected row's proposed name through the workflow and rebuilds the
    /// ranked review from the new result. Only the display name moves; the workflow owns the
    /// attribution invariants. The rebuild drops the view's selection, so rename gates again.
    /// </summary>
    private void RenameSelected(object? parameter)
    {
        CharacterReviewRowViewModel row = SelectedRows(parameter).Single();
        string before = row.Name;
        _workflow.RenameCharacter(row.CharacterId, row.ProposedName);
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Review,
            $"Renamed \"{before}\" to \"{row.ProposedName}\".");
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
    }

    private void MergeSelected(object? parameter)
    {
        string[] names = SelectedRows(parameter).Select(row => row.Name).ToArray();
        _workflow.MergeCharacters(SelectedRows(parameter).Select(row => row.CharacterId).ToArray());
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Review,
            $"Merged {names.Length} characters into one row: {string.Join(", ", names)}.");
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
    }

    private string[]? _stagedMergeIds;

    /// <summary>
    /// True while a merge selection waits for confirmation: staging stores the row identities and
    /// shows the prompt, but nothing reaches the workflow until Confirm runs.
    /// </summary>
    public bool IsMergeStaged => _stagedMergeIds is not null;

    private string _mergePromptText = "";

    /// <summary>
    /// The prompt's one line, naming how many characters the stored selection would merge and the
    /// one-way consequence. Empty while nothing is staged.
    /// </summary>
    public string MergePromptText
    {
        get => _mergePromptText;
        private set
        {
            if (_mergePromptText == value) return;
            _mergePromptText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MergePromptText)));
        }
    }

    /// <summary>
    /// Stores the selected row identities and asks for confirmation. The rows, the analysis, and
    /// the cast are untouched until <see cref="ConfirmMergeCommand"/> runs.
    /// </summary>
    private void StageMerge(object? parameter)
    {
        string[] characterIds = SelectedRows(parameter).Select(row => row.CharacterId).ToArray();
        if (characterIds.Length < 2)
            return;
        _stagedMergeIds = characterIds;
        MergePromptText = $"Merge {characterIds.Length} characters? A merged row cannot be split apart.";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsMergeStaged)));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Merges exactly the identities captured when staging happened and rebuilds the review, which
    /// also clears the prompt. A second confirm has nothing left to merge.
    /// </summary>
    private void ConfirmMerge()
    {
        if (_stagedMergeIds is not { } characterIds)
            return;
        _workflow.MergeCharacters(characterIds);
        Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Review,
            $"Merged {characterIds.Length} characters into one row.");
        ReplaceReviewRows(_workflow.ReadSnapshot().Analysis);
    }

    /// <summary>Drops the staged merge and keeps every row, the analysis, and the cast as they stand.</summary>
    private void DismissMerge() => ClearMergeStaging();

    /// <summary>Clears the stored selection and prompt, publishing both bindings.</summary>
    private void ClearMergeStaging()
    {
        if (_stagedMergeIds is null && _mergePromptText.Length == 0)
            return;
        _stagedMergeIds = null;
        MergePromptText = "";
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsMergeStaged)));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// The rename/merge commands receive the view's selected review rows as their command
    /// parameter (an IList of row view models); anything else reads as no selection.
    /// </summary>
    private static IEnumerable<CharacterReviewRowViewModel> SelectedRows(object? parameter) =>
        parameter is System.Collections.IList rows ? rows.Cast<CharacterReviewRowViewModel>() : [];

    private void ReplaceRows(BookSnapshot book)
    {
        RebuildChapterRows(book);
        // A fresh import invalidates the previous analysis; the review area empties with it.
        ReplaceReviewRows(book.Analysis);
        // The new conversion's preview area starts empty, so any running preview stops with it.
        Casting.ResetForNewImport();
        SyncShellStatus();
    }

    /// <summary>
    /// Fills the Book rows from one snapshot: every chapter of the live import, in spine order,
    /// because the virtualized list scrolls the whole book instead of truncating it. Inclusion is
    /// the count line's fact, so each row republishes the line as soon as a single toggle settles
    /// through the workflow; a bulk write drives its rows itself, so this handler does not publish
    /// once per row of a five-hundred-chapter book.
    /// </summary>
    private void RebuildChapterRows(BookSnapshot book)
    {
        Rows.Clear();
        foreach (ChapterInclusion chapter in book.Chapters)
        {
            var row = new ChapterRowViewModel(chapter, _workflow);
            row.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(ChapterRowViewModel.Included) && !_bulkInclusionWrite)
                    SyncShellStatus();
            };
            Rows.Add(row);
        }
    }

    /// <summary>Whether the analysis published review rows to show.</summary>
    public bool HasReviewRows => ReviewRows.Count > 0;

    private void ReplaceReviewRows(AnalysisResult? result)
    {
        // Rebuilding the rows invalidates any staged merge: the stored identities may no longer
        // name the same rows after a rename, merge, import, or discard.
        ClearMergeStaging();
        ReviewRows.Clear();
        if (result is null)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasReviewRows)));
            SyncShellStatus();
            return;
        }
        int rank = 1;
        foreach (CharacterReview character in result.Characters)
            ReviewRows.Add(new CharacterReviewRowViewModel(character, rank++));
        // The cast roles follow the live analysis: new, renamed, and merged rows replace the
        // role list; assignments and readiness re-read from the workflow.
        Casting.RefreshRoles();
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasReviewRows)));
        SyncShellStatus();
    }
}
