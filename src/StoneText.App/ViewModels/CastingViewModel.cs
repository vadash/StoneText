using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using StoneText.App.Edge;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The casting picker over the Edge catalog: rows grouped by gender with a per-row accent label,
/// one refresh operation whose outage keeps the last catalog visible and stale-marked, and
/// saved-choice retention. Preview is strictly one at a time: starting a new preview cancels the
/// previous synthesis request through the real provider cancellation and stops its playback, and
/// a late reply from a cancelled preview neither plays nor commits anything. Preview never
/// alters casting state.
/// </summary>
internal sealed class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>The exact sentence every preview synthesizes; never book text.</summary>
    public const string PreviewSentence = "The quick brown fox jumps over the lazy dog.";

    private static readonly (string Header, VoiceGender Gender)[] GenderGroups =
    [
        ("Male voices", VoiceGender.Male),
        ("Female voices", VoiceGender.Female),
        ("Unknown gender", VoiceGender.Unknown),
    ];

    private readonly BookWorkflow _workflow;
    private readonly IEdgeSpeechProvider _provider;
    private readonly Action<Action> _marshal;
    private readonly IPreviewPlayer _player;

    /// <summary>The session's saved voice choice; assignment persistence is a later ticket.</summary>
    private readonly VoiceReference? _savedChoice;

    // Rows watched for selection changes; unsubscribed on every rebuild so retired rows cannot
    // keep the view model alive through the PropertyChanged handler.
    private readonly List<CastingRowViewModel> _observedRows = [];

    private bool _refreshing;
    private bool _isStale;
    private string _staleNotice = "";
    private bool _hasCatalog;
    private VoiceReference? _selectedReference;
    private CancellationTokenSource? _previewCancellation;
    private int _previewGeneration;
    private string? _previewFilePath;

    public CastingViewModel(
        BookWorkflow workflow,
        IEdgeSpeechProvider provider,
        Action<Action> marshal,
        IPreviewPlayer player,
        VoiceReference? savedChoice = null)
    {
        _workflow = workflow;
        _provider = provider;
        _marshal = marshal;
        _player = player;
        _savedChoice = savedChoice;
        _player.OpenFailed += message =>
            _marshal(() => PreviewFailed?.Invoke($"Voice preview playback failed: {message}"));
        RefreshCommand = new RelayCommand(
            () => _ = RefreshAsync(),
            () => !_refreshing && _workflow.CurrentImport is not null);
    }

    public ObservableCollection<CastingGroupViewModel> Groups { get; } = [];

    public ICommand RefreshCommand { get; }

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

    /// <summary>Raised on the marshal context with a user-visible preview failure (synthesis or playback).</summary>
    public event Action<string>? PreviewFailed;

    /// <summary>Raised on the marshal context when the first catalog retrieval fails, so no catalog exists to keep.</summary>
    public event Action<string>? RefreshFailed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Refresh is the same Catalog operation every time. On an outage the last success stays
    /// visible and stale-marked; with no prior success the failure is visible instead.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_refreshing || _workflow.CurrentImport is null)
            return;
        IsRefreshing = true;
        try
        {
            EdgeCatalogResult catalog = await Task.Run(
                () => _provider.Catalog(CancellationToken.None)).ConfigureAwait(true);
            _marshal(() =>
            {
                _hasCatalog = true;
                IsStale = false;
                StaleNotice = "";
                RebuildGroups(catalog.Records);
            });
        }
        catch (EdgeFailedException failure)
        {
            _marshal(() =>
            {
                if (!_hasCatalog)
                {
                    RefreshFailed?.Invoke($"The voice catalog could not be retrieved: {failure.Message}");
                    return;
                }
                IsStale = true;
                StaleNotice = "The voice catalog could not be refreshed; the list below is the last retrieved catalog. "
                    + failure.Message;
            });
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Plays the constant preview sentence with one voice through the real Synthesize operation
    /// into the conversion's preview area, then plays the finalized file. The generation counter
    /// is the correlated guard: every replacement and every stop advances it, so a late reply
    /// from a cancelled preview can neither play nor commit anything.
    /// </summary>
    public async Task PreviewAsync(CastingRowViewModel row)
    {
        if (!row.IsAvailable || _workflow.CurrentImport is null)
            return;
        StopPreview();
        int generation = ++_previewGeneration;
        // The generation in the file name keeps concurrent preview runs from sharing one file.
        string destination = Path.Combine(
            _workflow.CurrentImport.WorkRoot, "preview", $"preview-{generation}-{row.VoiceId}.mp3");
        var request = new EdgeSynthesisRequest(row.Reference, PreviewSentence, destination);
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        try
        {
            await Task.Run(
                () => _provider.Synthesize(request, EdgeSynthesisSettings.Default, cancellation.Token),
                cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            DeletePreviewFile(destination);
            return;
        }
        catch (EdgeFailedException failure)
        {
            DeletePreviewFile(destination);
            if (generation == _previewGeneration)
                _marshal(() => PreviewFailed?.Invoke($"Voice preview failed: {failure.Message}"));
            return;
        }
        if (generation != _previewGeneration)
        {
            // Late reply from a replaced preview: neither plays nor commits anything.
            DeletePreviewFile(destination);
            return;
        }
        _marshal(() =>
        {
            if (generation != _previewGeneration)
                return;
            try
            {
                _player.Open(destination);
                _player.Play();
                _previewFilePath = destination;
            }
            catch (Exception failure)
            {
                PreviewFailed?.Invoke($"Voice preview playback failed: {failure.Message}");
            }
        });
    }

    /// <summary>
    /// Stops the running preview: cancels the synthesis request, closes the player so the file is
    /// released before its deletion, and deletes the file. Safe when idle.
    /// </summary>
    public void StopPreview()
    {
        _previewGeneration++;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
        string? path = _previewFilePath;
        _previewFilePath = null;
        if (path is null)
            return;
        _player.Close();
        DeletePreviewFile(path);
    }

    /// <summary>A fresh import owns a new conversion whose preview area starts empty.</summary>
    public void ResetForNewImport()
    {
        StopPreview();
        foreach (CastingRowViewModel observed in _observedRows)
            observed.PropertyChanged -= OnRowChanged;
        _observedRows.Clear();
        Groups.Clear();
        _hasCatalog = false;
        IsStale = false;
        StaleNotice = "";
    }

    private void DeletePreviewFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _marshal(() => PreviewFailed?.Invoke($"Could not delete the preview file: {failure.Message}"));
        }
    }

    /// <summary>
    /// Rebuilds the grouped rows: gender groups in fixed order, plus a separate saved-choice
    /// group when the selected voice no longer comes back from the catalog. The selection
    /// survives every refresh; a saved choice the catalog dropped or marked unusable stays
    /// selected and visible with its reason, and new use of it stays blocked — never erased.
    /// </summary>
    private void RebuildGroups(IReadOnlyList<VoiceCatalogRecord> records)
    {
        foreach (CastingRowViewModel observed in _observedRows)
            observed.PropertyChanged -= OnRowChanged;
        _observedRows.Clear();

        VoiceReference? keep = _selectedReference ?? _savedChoice;
        List<CastingRowViewModel> rows = records.Select(CreateRow).ToList();
        CastingRowViewModel? selected = rows.FirstOrDefault(row => row.Reference == keep);
        CastingRowViewModel? retained = null;
        if (keep is not null && selected is null)
        {
            retained = CreateRow(new VoiceCatalogRecord(
                keep, BuiltIn: false, DisplayName: keep.VoiceId, Description: null,
                VoiceGender.Unknown, VoiceAccent.Unknown, SourceRevision: null,
                Available: false, ProblemReason: "The saved voice is no longer in the service catalog."));
        }
        (selected ?? retained)?.RetainSelection();

        Groups.Clear();
        foreach ((string header, VoiceGender gender) in GenderGroups)
        {
            List<CastingRowViewModel> groupRows = rows.Where(row => row.Gender == gender).ToList();
            if (groupRows.Count > 0)
                Groups.Add(new CastingGroupViewModel(header, groupRows));
        }
        if (retained is not null)
            Groups.Add(new CastingGroupViewModel("Saved choice", [retained]));
        _selectedReference = (selected ?? retained)?.Reference;
    }

    private CastingRowViewModel CreateRow(VoiceCatalogRecord record)
    {
        // The row command references the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            record.Reference, record.DisplayName, record.Gender, record.Accent,
            record.Available, record.ProblemReason,
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && _workflow.CurrentImport is not null);
        row.PropertyChanged += OnRowChanged;
        _observedRows.Add(row);
        return row;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CastingRowViewModel.IsSelected))
            return;
        var row = (CastingRowViewModel)sender!;
        if (row.IsSelected)
        {
            _selectedReference = row.Reference;
            foreach (CastingRowViewModel other in _observedRows)
                if (!ReferenceEquals(other, row) && other.IsSelected)
                    other.IsSelected = false;
        }
        else if (_selectedReference == row.Reference)
        {
            _selectedReference = null;
        }
    }
}
