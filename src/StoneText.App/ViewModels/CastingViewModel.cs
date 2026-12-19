using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using StoneText.App.Analysis;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Workspace;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The role-centric casting screen over the workflow's cast state. Role rows read the
/// workflow's roles, assignments, and readiness gate; selecting a role retargets the screen's one
/// voice picker to it, and a picker voice click takes that voice for it. The picker carries one
/// column per provider, in registry order, each split into a female section above a male section,
/// whether or not the provider can run; an unavailable provider's column stays disabled with its
/// reason. The columns are narrowed by the accent selection (US + UK on by default, unknown
/// accents off until broadened) and by the name filter, which matches the display name or the
/// accent label. Without an import the role list prompts for one and the picker still offers the
/// catalog for audition. A voice another role holds reads with an in use tag; selecting it takes the
/// voice from that role, which the workflow performs by moving an automatic holder and leaving a
/// manual holder visibly unassigned. A voice a fallback row holds is tagged in use and refused,
/// because the two fallback rows reserve their voices. The picker is the screen's whole assignment
/// surface: a role selection restates each fixed row's one mark without moving the table, and a
/// voice pick lands on the active role. The filter governs offered rows only, so a choice it
/// hides leaves the table while the assignment stands and the title names it; an unusable catalog
/// record stays struck with its reason. A
/// refresh that fails keeps the catalog the workflow already holds and the picker simply shows it
/// again, because the cast is judged by what the catalog says about a voice, never by how recently
/// it said it. Readiness is a status read from the workflow, never a button. Preview plays the
/// cached recording of the fixed sentence and synthesizes only on a miss, into the derived cache
/// under the DATA root rather than any conversion's work tree, so it needs no imported book. It is
/// strictly one at a time: starting a new preview stops the previous playback and cancels its
/// pending synthesis, a hit plays at once even while the book is locked, a miss under the lock is
/// refused with the lock's reason and never synthesizes, a late reply neither plays nor reports,
/// and an entry that fails to decode is evicted so the next click records it again.
/// A failed synthesis of one voice's fixed sentence marks that voice's row with its reason for
/// the session only; the row stays listed and assignable, and the voice's next successful
/// preview clears the mark. Preview never alters casting state. The background warm-up fills
/// the derived preview cache for the providers whose latest catalog read succeeded, after the
/// startup refresh, after every later refresh, and when Casting opens; it pauses while a
/// conversion runs and yields
/// to the user's own preview, and it is cancelled and reaped when the window closes. One
/// Randomize press re-plans the characters that hold no manual choice through the workflow's
/// round-aware plan and gates on the next round's plan changing something; it is unavailable
/// until all four static rows hold a manual voice, and the blocked text then names the missing
/// rows. The count text says how many characters the next press would fill or that it would
/// change nothing, and the blocked text lists the characters a press could not fill with the
/// remedies to fix them, standing even while the press is disabled. Once a conversion
/// exists or is starting the checkpoint froze the cast, so the screen is not editable:
/// selection, preference, refresh, and randomize change nothing while Stop still releases a
/// running preview and a cached preview still plays. Every failure the screen owns — a failed
/// preview, a failed warm-up provider, a failed catalog read, a refused assignment — lands on one
/// non-modal line here, and the same message reaches the window's bottom line through
/// <see cref="FailureRecorded"/>. A degraded pass, such as skipped warm-up voices or a partial
/// catalog, shows on the same line and reaches the bottom line through
/// <see cref="WarningRecorded"/>.
/// </summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>The exact sentence every preview synthesizes; never book text.</summary>
    public const string PreviewSentence = "The quick brown fox jumps over the lazy dog.";

    /// <summary>The screen's one preview player semantics owner; the Voice library's Phonon detail
    /// borrows it so both screens share the fixed sentence, the cache, and the one-at-a-time rule.</summary>
    internal PreviewAudition Audition => _audition;

    private readonly BookWorkflow _workflow;
    private readonly TtsProviderRegistry _providers;
    private readonly ConfigDocument _document;
    private readonly PreviewAudition _audition;
    private readonly Action<Action> _marshal;
    private readonly Action<Action> _post;
    private readonly Activity.IActivitySink? _activity;
    private readonly Dispatcher _dispatcher;

    // Serializes the screen's own publications. A conversion settles on whichever thread
    // completed it, and the settle sync of the main view model reaches ResetForNewImport and
    // RefreshRoles from there while a progress report reaches it from the reporting thread; two
    // rebuilds interleaved would clear and fill RoleRows at the same time. Publication is short
    // and never waits on the UI thread, so the gate is held only for the state transfer itself.
    private readonly object _stateGate = new();

    private bool _refreshing;
    private CastRoleRowViewModel? _selectedRoleRow;
    private CastingRowViewModel? _selectedRow;
    private bool _isUsAccentEnabled = true;
    private bool _isUkAccentEnabled = true;
    private bool _isOtherAccentsEnabled;
    private string _nameFilter = "";
    private bool _isReady;
    private string _readinessText = "";
    private string _randomizeCountText = "";
    private string _randomizeBlockedText = "";
    private string _catalogProblemText = "";
    private string _assignmentProblemText = "";
    private string _castingFailureText = "";
    private string _pickerTitle = "";
    private RandomizeOffer? _randomizeOffer;
    private double _previewDurationMilliseconds;
    private IReadOnlyList<CastingPickColumnViewModel> _pickerColumns = [];

    /// <summary>
    /// <paramref name="activity"/> receives the screen's facts: the catalog's voice count after
    /// a read, the warm-up pass's start and end, and each randomize press's filled count. Null
    /// keeps the screen silent for callers that bind no dock.
    /// <paramref name="post"/> queues background notifications without waiting for the UI thread;
    /// null falls back to <paramref name="marshal"/>, so tests stay inline.
    /// </summary>
    public CastingViewModel(
        BookWorkflow workflow,
        TtsProviderRegistry providers,
        Action<Action> marshal,
        IPreviewPlayer player,
        ConfigDocument document,
        Activity.IActivitySink? activity = null,
        Action<Action>? post = null)
    {
        _workflow = workflow;
        _providers = providers;
        _document = document;
        _marshal = marshal;
        _post = post ?? marshal;
        _activity = activity;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _store = new PreviewStore(
            new PreviewCache(workflow.DataRoot),
            providers,
            PreviewSentence,
            () => PronunciationLexicon.Load(workflow.DataRoot));
        _priority = new PreviewWorkPriority();
        _warmup = CreateWarmup();
        _audition = new PreviewAudition(
            _store, providers, () => workflow.ReadSnapshot().Lock, ProviderRevision, _priority, player, marshal);
        _audition.Failed += message =>
        {
            ReportFailure(message);
            PreviewFailed?.Invoke(message);
        };
        _audition.SynthesisFailed += MarkVoiceFailed;
        _audition.StateChanged += SyncPreviewState;
        RefreshCommand = new RelayCommand(
            () => _ = RefreshAsync(),
            () => !_refreshing && HasImport && IsEditable);
        ClearNameFilterCommand = new RelayCommand(() => NameFilter = "", () => NameFilter.Length > 0);
        RandomizeCommand = new RelayCommand(RunRandomize, CanRandomize);
        RefreshRoles();
    }

    /// <summary>
    /// The press is available only when it would change something: the cached offer for the next
    /// round says it changes the cast, and the checkpoint has not frozen the screen. The offer is
    /// null without an analysis, which is the analysis gate.
    /// </summary>
    private bool CanRandomize() => _randomizeOffer is { Changes: true } && IsEditable;

    /// False once a conversion exists or is starting: the checkpoint froze the cast.
    /// </summary>
    public bool IsEditable
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return book.IsCastEditable;
        }
    }

    /// <summary>
    /// Whether the accent checkboxes accept a change: the cast is editable and no warm-up pass
    /// owns the accent selection while it runs. The name filter and Randomize keep their own gates.
    /// </summary>
    public bool IsAccentSelectionEditable => IsEditable && !IsWarmingUp;

    /// <summary>The speaking roles: narrator and unknown speaker first, then the ranked characters.</summary>
    public ObservableCollection<CastRoleRowViewModel> RoleRows { get; } = [];

    /// <summary>
    /// The voice columns: one column per provider, in registry order, each split into a female
    /// section above a male section. Every section carries its provider's voices of that gender,
    /// with the accent and name filters applied; an unavailable provider's column stays in place,
    /// disabled and empty.
    /// </summary>
    public IReadOnlyList<CastingPickColumnViewModel> PickerColumns
    {
        get => _pickerColumns;
        private set
        {
            if (ReferenceEquals(_pickerColumns, value)) return;
            _pickerColumns = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PickerColumns)));
        }
    }

    /// <summary>
    /// Every picker row flattened in column order then row order. The columns are the surface;
    /// this list exists so callers can read the whole offer as one sequence.
    /// </summary>
    public ObservableCollection<CastingRowViewModel> Rows { get; } = [];

    /// <summary>
    /// The active role row, bound TwoWay to the role list's native selection. Picking a role
    /// restates every fixed row's mark and the title in place: the offer is never rebuilt and the
    /// picker's scroll offset never moves. The selection follows the new role's current voice.
    /// </summary>
    public CastRoleRowViewModel? SelectedRoleRow
    {
        get => _selectedRoleRow;
        set
        {
            if (_selectedRoleRow == value)
                return;
            _selectedRoleRow = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRoleRow)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSelectedRole)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectedRolePreferenceEditable)));
            AssignmentProblemText = "";
            SyncFromWorkflow();
            _selectedRow = Rows.FirstOrDefault(row => row.IsCurrentChoice);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }
    }

    /// <summary>
    /// The view's single picker selection, bound TwoWay to SelectedItem: WPF owns exclusivity.
    /// Setting it assigns the voice to the active role through the workflow, so a voice an
    /// ordinary role holds is taken from that role. A voice the shared answer refuses, an
    /// unavailable voice, and a take the guard refuses change nothing: the refusal reason reaches
    /// <see cref="AssignmentProblemText"/>, and because deselection is not unassignment the
    /// selection falls back to the role's current choice.
    /// </summary>
    public CastingRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_selectedRow == value)
                return;
            if (!IsEditable)
            {
                // The checkpoint froze the cast: restore the visible choice and change nothing.
                RestoreSelection();
                return;
            }
            if (value is not null && !value.IsSelectable)
            {
                AssignmentProblemText = value.MarkReason ?? value.RefusalReason ?? "";
                RestoreSelection();
                return;
            }
            if (value is null || _selectedRoleRow is null)
            {
                RestoreSelection();
                return;
            }
            if (!TryAssign(_selectedRoleRow.Role, value.Reference))
            {
                RestoreSelection();
                return;
            }
            StopAuditionAfterAssignment(value.Reference);
            _selectedRow = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
            SyncFromWorkflow();
        }
    }

    /// <summary>
    /// Takes a picker row's voice for the active role, from the row's own select action. A row
    /// that somehow lost selectability reports the same shared refusal reason the selection
    /// setter does, instead of returning silently.
    /// </summary>
    private void AssignToActiveRole(CastingRowViewModel row)
    {
        if (_selectedRoleRow is null || !IsEditable)
            return;
        if (!row.IsSelectable)
        {
            AssignmentProblemText = row.MarkReason ?? row.RefusalReason ?? "";
            return;
        }
        if (!TryAssign(_selectedRoleRow.Role, row.Reference))
            return;
        StopAuditionAfterAssignment(row.Reference);
        _selectedRow = row;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        SyncFromWorkflow();
    }

    /// <summary>The offered voices' accent selection: US and UK are on by default; the unknown-accent
    /// bucket (everything en-US/en-GB does not map to) stays off until broadened. The same selection
    /// chooses the next press's voices, so every edit also refreshes the offer the press shows.</summary>
    public bool IsUsAccentEnabled
    {
        get => _isUsAccentEnabled;
        set
        {
            if (_isUsAccentEnabled == value) return;
            _isUsAccentEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUsAccentEnabled)));
            RebuildPickerColumns();
            SyncFromWorkflow();
        }
    }

    public bool IsUkAccentEnabled
    {
        get => _isUkAccentEnabled;
        set
        {
            if (_isUkAccentEnabled == value) return;
            _isUkAccentEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUkAccentEnabled)));
            RebuildPickerColumns();
            SyncFromWorkflow();
        }
    }

    public bool IsOtherAccentsEnabled
    {
        get => _isOtherAccentsEnabled;
        set
        {
            if (_isOtherAccentsEnabled == value) return;
            _isOtherAccentsEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOtherAccentsEnabled)));
            RebuildPickerColumns();
            SyncFromWorkflow();
        }
    }

    /// <summary>The active picker's title, naming the role whose voices are offered.</summary>
    public string PickerTitle
    {
        get => _pickerTitle;
        private set
        {
            if (_pickerTitle == value) return;
            _pickerTitle = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PickerTitle)));
        }
    }

    /// <summary>
    /// The user-visible reason the last take left the cast unchanged, empty when nothing was
    /// refused. A take refused for a known reason carries the shared assignability answer's
    /// text, and a take the workflow refuses carries the guard's exception text, so a refused
    /// row never reverts silently.
    /// </summary>
    public string AssignmentProblemText
    {
        get => _assignmentProblemText;
        private set
        {
            if (_assignmentProblemText == value) return;
            _assignmentProblemText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AssignmentProblemText)));
            if (value.Length > 0)
                ReportFailure(value);
        }
    }

    /// <summary>The workflow readiness gate as a status: the deficient roles by name, or ready.</summary>
    public bool IsReady
    {
        get => _isReady;
        private set
        {
            if (_isReady == value) return;
            _isReady = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsReady)));
        }
    }

    public string ReadinessText
    {
        get => _readinessText;
        private set
        {
            if (_readinessText == value) return;
            _readinessText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReadinessText)));
            Announce(value);
        }
    }

    public ICommand RefreshCommand { get; }

    /// <summary>
    /// One press plans every role without a manual choice and opens a new cast round. The press
    /// stays disabled while the next round's plan would change nothing, so a disabled press never
    /// advances the round.
    /// </summary>
    public ICommand RandomizeCommand { get; }

    public bool IsRefreshing
    {
        get => _refreshing;
        private set
        {
            if (_refreshing == value) return;
            _refreshing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRefreshing)));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// What the next press would do, shown before it runs: the roles the next round's plan would
    /// fill, or a line saying the press would change nothing. Empty while no analysis has run.
    /// </summary>
    public string RandomizeCountText
    {
        get => _randomizeCountText;
        private set
        {
            if (_randomizeCountText == value) return;
            _randomizeCountText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RandomizeCountText)));
        }
    }

    /// <summary>
    /// The roles the next press cannot fill, one line each with the remedies. It stands even while
    /// the press is disabled, because the remedy is what makes the press possible again.
    /// </summary>
    public string RandomizeBlockedText
    {
        get => _randomizeBlockedText;
        private set
        {
            if (_randomizeBlockedText == value) return;
            _randomizeBlockedText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RandomizeBlockedText)));
        }
    }

    /// <summary>
    /// The last synchronous randomize preview's wall time, invariant-formatted so a reader parses
    /// it as a number. The product target is 50 ms at 500 characters. The opt-in carry-over smoke
    /// reads this text on the proving machine as the only evidence of the read's real cost, so the
    /// text carries the measured value and is never rounded to a friendlier figure.
    /// </summary>
    public string PreviewDurationText => _previewDurationMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Stores one measurement and announces it, so the harness reads the latest read only.</summary>
    private void SetPreviewDuration(double milliseconds)
    {
        if (_previewDurationMilliseconds.Equals(milliseconds)) return;
        _previewDurationMilliseconds = milliseconds;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewDurationText)));
    }

    /// <summary>
    /// The providers that contributed nothing to the last completed catalog read, one line each
    /// already naming its provider; empty when every held provider's catalog arrived. A partial
    /// read keeps the other providers' rows and reports here, so the failure stays visible
    /// without a dialog.
    /// </summary>
    public string CatalogProblemText
    {
        get => _catalogProblemText;
        private set
        {
            if (_catalogProblemText == value) return;
            _catalogProblemText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CatalogProblemText)));
        }
    }

    /// <summary>
    /// The Casting screen's one non-modal failure line: the latest failed preview, warm-up
    /// problem, catalog read, or refused assignment. Empty means no line. A failure reaches the
    /// window's bottom line with the same message through <see cref="FailureRecorded"/>. A
    /// degraded pass that continued reaches it through <see cref="WarningRecorded"/> with the
    /// generic Activity fact, while this line may keep the detailed message and its ids.
    /// </summary>
    public string CastingFailureText
    {
        get => _castingFailureText;
        private set
        {
            if (_castingFailureText == value) return;
            _castingFailureText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CastingFailureText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCastingFailure)));
        }
    }

    /// <summary>Whether the Casting failure line shows.</summary>
    public bool HasCastingFailure => _castingFailureText.Length > 0;

    /// <summary>Raised on the marshal context with the same message the Casting line shows.</summary>
    public event Action<string>? FailureRecorded;

    /// <summary>
    /// Raised on the marshal context for a degraded pass that continued, carrying the Activity
    /// row's fact, so the window writes a Warning row instead of an Error row.
    /// </summary>
    public event Action<string>? WarningRecorded;

    /// <summary>
    /// Puts a failure on the Casting line and tells the window, so a failure the user cannot see
    /// because another screen is active still reaches the bottom line by name.
    /// </summary>
    public void ReportFailure(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        CastingFailureText = message;
        FailureRecorded?.Invoke(message);
    }

    /// <summary>
    /// Puts a degraded pass on the Casting line and tells the window, so a run that continued
    /// still shows the fact without an Error row. <paramref name="activityMessage"/> is the
    /// user-facing fact for the Activity row when the Casting line carries diagnostics, because
    /// an Activity row names no id, service, path, or stack.
    /// </summary>
    public void ReportWarning(string message, string? activityMessage = null)
    {
        if (string.IsNullOrEmpty(message))
            return;
        CastingFailureText = message;
        WarningRecorded?.Invoke(activityMessage ?? message);
    }

    /// <summary>Raised on the marshal context with a user-visible preview failure (synthesis or playback).</summary>
    public event Action<string>? PreviewFailed;

    /// <summary>
    /// Raised on the marshal context when a catalog read returns no catalog at all, so there is
    /// nothing to keep. A partial read is not raised here: it is the catalog problem notice.
    /// </summary>
    public event Action<string>? RefreshFailed;

    public event PropertyChangedEventHandler? PropertyChanged;
}
