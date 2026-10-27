using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workspace;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The role-centric casting screen over the workflow's cast state. Role rows read the
/// workflow's roles, assignments, and readiness gate; the per-role picker offers the
/// workflow-held catalog grouped by metadata gender, narrowed by the accent filter (US + UK on
/// by default, unknown accents off until broadened). Selecting an offered voice assigns it to
/// the active role through the workflow, which enforces the reserved-voice rule: a voice
/// another role chose is crossed out and unselectable in this picker, while the owning role
/// keeps it selectable. The filter governs offered rows only — the active role's own choice and
/// every reserved voice stay visible, and a choice the catalog dropped or marked unusable stays
/// selected with its reason, never erased. Refresh keeps the last catalog stale-marked during
/// an outage. Readiness is a status read from the workflow, never a button. Preview is strictly
/// one at a time: starting a new preview cancels the previous synthesis request and stops its
/// playback, and a late reply from a cancelled preview neither plays nor commits anything.
/// Preview never alters casting state. Auto cast and recast fill every character role that
/// lacks a manual assignment through the workflow's plan, gated on the analysis being present;
/// the standing count text shows how many characters the next pass would fill before it runs,
/// and the blocked text lists the roles a pass could not fill with the remedies to fix them.
/// Once a conversion exists or is starting the checkpoint froze the cast, so the screen is not
/// editable: selection, preference, preview, refresh, and casting passes change nothing while
/// Stop still releases a running preview.
/// </summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>The exact sentence every preview synthesizes; never book text.</summary>
    public const string PreviewSentence = "The quick brown fox jumps over the lazy dog.";

    // The fixed gender order of the flat rows; the view's CollectionViewSource groups on the
    // row GroupHeader in encounter order, so this order is what fixes the visible group order.
    private static readonly VoiceGender[] GenderOrder =
        [VoiceGender.Male, VoiceGender.Female, VoiceGender.Unknown];

    private readonly BookWorkflow _workflow;
    private readonly TtsProviderRegistry _providers;
    private readonly Action<Action> _marshal;
    private readonly IPreviewPlayer _player;
    private readonly Dispatcher _dispatcher;

    // Serializes the screen's own publications. A conversion settles on whichever thread
    // completed it, and the settle sync of the main view model reaches ResetForNewImport and
    // RefreshRoles from there while a progress report reaches it from the reporting thread; two
    // rebuilds interleaved would clear and fill RoleRows at the same time. Publication is short
    // and never waits on the UI thread, so the gate is held only for the state transfer itself.
    private readonly object _stateGate = new();

    private bool _refreshing;
    private bool _isStale;
    private string _staleNotice = "";
    private CastRoleRowViewModel? _selectedRoleRow;
    private CastingRowViewModel? _selectedRow;
    private bool _isUsAccentEnabled = true;
    private bool _isUkAccentEnabled = true;
    private bool _isOtherAccentsEnabled;
    private bool _isReady;
    private string _readinessText = "";
    private string _autoCastCountText = "";
    private string _autoCastBlockedText = "";
    private string _pickerTitle = "";
    private CancellationTokenSource? _previewCancellation;
    private int _previewGeneration;
    private string? _previewFilePath;

    public CastingViewModel(
        BookWorkflow workflow,
        TtsProviderRegistry providers,
        Action<Action> marshal,
        IPreviewPlayer player)
    {
        _workflow = workflow;
        _providers = providers;
        _marshal = marshal;
        _player = player;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _player.OpenFailed += message =>
            _marshal(() => PreviewFailed?.Invoke($"Voice preview playback failed: {message}"));
        RefreshCommand = new RelayCommand(
            () => _ = RefreshAsync(),
            () => !_refreshing && HasImport && IsEditable);
        AutoCastCommand = new RelayCommand(
            () => RunAutomaticCast(_workflow.AutoCast),
            CanRunAutomaticCast);
        RecastCommand = new RelayCommand(
            () => RunAutomaticCast(_workflow.RecastAutomatic),
            CanRunAutomaticCast);
        RefreshRoles();
    }

    /// <summary>
    /// Automatic casting needs an analysis to plan from and an editable cast; both facts come from
    /// one snapshot, so a command gate can never read an analysis the cast no longer belongs to.
    /// </summary>
    private bool CanRunAutomaticCast()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        return book.Analysis is not null && book.IsCastEditable;
    }

    private bool HasImport => _workflow.ReadSnapshot().HasImport;

    /// <summary>
    /// False once a conversion exists or is starting: the checkpoint froze the cast, so the
    /// screen refuses every change instead of surfacing the workflow's lock as an error.
    /// </summary>
    public bool IsEditable => _workflow.ReadSnapshot().IsCastEditable;

    /// <summary>The speaking roles: narrator and unknown speaker first, then the ranked characters.</summary>
    public ObservableCollection<CastRoleRowViewModel> RoleRows { get; } = [];

    /// <summary>The active role's picker rows: offered voices, its own choice, and reserved voices.</summary>
    public ObservableCollection<CastingRowViewModel> Rows { get; } = [];

    /// <summary>
    /// The active role row, bound TwoWay to the role list's native selection: picking a role
    /// swaps the picker to that role's view of the catalog.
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
            PickerTitle = value is null ? "" : $"Voice picker — {value.DisplayName}";
            RebuildPickerRows();
        }
    }

    /// <summary>
    /// The view's single picker selection, bound TwoWay to SelectedItem: WPF owns exclusivity.
    /// Setting it assigns the voice to the active role through the workflow; a reserved or
    /// unusable voice is refused, and deselection is not unassignment, so the selection falls
    /// back to the role's current choice in those cases.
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
            if (value is null || _selectedRoleRow is null || !value.IsSelectable)
            {
                RestoreSelection();
                return;
            }
            try
            {
                _workflow.AssignVoice(_selectedRoleRow.Role, value.Reference);
            }
            catch (ArgumentException)
            {
                // The workflow's reserved-voice guard refused: nothing changed.
                RestoreSelection();
                return;
            }
            _selectedRow = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
            SyncFromWorkflow();
        }
    }

    /// <summary>The offered voices' accent filter: US and UK are on by default; the unknown-accent
    /// bucket (everything en-US/en-GB does not map to) stays off until broadened.</summary>
    public bool IsUsAccentEnabled
    {
        get => _isUsAccentEnabled;
        set
        {
            if (_isUsAccentEnabled == value) return;
            _isUsAccentEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUsAccentEnabled)));
            RebuildPickerRows();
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
            RebuildPickerRows();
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
            RebuildPickerRows();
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
        }
    }

    public ICommand RefreshCommand { get; }

    /// <summary>Fills every character role without a manual assignment from the workflow's plan.</summary>
    public ICommand AutoCastCommand { get; }

    /// <summary>Replaces every automatic assignment with a fresh plan choice; manual assignments stay.</summary>
    public ICommand RecastCommand { get; }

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
    /// True when the visible catalog is the last success kept after a refresh outage. Staleness
    /// never implies online availability.
    /// </summary>
    public bool IsStale
    {
        get => _isStale;
        private set
        {
            if (_isStale == value) return;
            _isStale = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsStale)));
        }
    }

    public string StaleNotice
    {
        get => _staleNotice;
        private set
        {
            if (_staleNotice == value) return;
            _staleNotice = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StaleNotice)));
        }
    }

    /// <summary>How many characters the next automatic pass would fill, shown before it runs; zero means there is nothing to fill.</summary>
    public string AutoCastCountText
    {
        get => _autoCastCountText;
        private set
        {
            if (_autoCastCountText == value) return;
            _autoCastCountText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutoCastCountText)));
        }
    }

    /// <summary>The roles the last automatic pass could not fill, one line each with the remedies; empty when nothing is blocked or no pass has run.</summary>
    public string AutoCastBlockedText
    {
        get => _autoCastBlockedText;
        private set
        {
            if (_autoCastBlockedText == value) return;
            _autoCastBlockedText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutoCastBlockedText)));
        }
    }

    /// <summary>Raised on the marshal context with a user-visible preview failure (synthesis or playback).</summary>
    public event Action<string>? PreviewFailed;

    /// <summary>Raised on the marshal context when the first catalog retrieval fails, so no catalog exists to keep.</summary>
    public event Action<string>? RefreshFailed;

    public event PropertyChangedEventHandler? PropertyChanged;
}
