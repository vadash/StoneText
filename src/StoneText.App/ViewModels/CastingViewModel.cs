using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using StoneText.App.Edge;
using StoneText.App.Workspace;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The casting picker over the workflow-held Edge catalog: flat rows in fixed gender order that
/// the view's grouped ListBox presents, one refresh operation whose outage keeps the last
/// catalog visible and stale-marked (the workflow keeps the result), and saved-choice retention.
/// Preview is strictly one at a time: starting a new preview cancels the previous synthesis
/// request through the real provider cancellation and stops its playback, and a late reply from
/// a cancelled preview neither plays nor commits anything. Preview never alters casting state.
/// </summary>
internal sealed class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>The exact sentence every preview synthesizes; never book text.</summary>
    public const string PreviewSentence = "The quick brown fox jumps over the lazy dog.";

    // The fixed gender order of the flat rows; the view's CollectionViewSource groups on the
    // row GroupHeader in encounter order, so this order is what fixes the visible group order.
    private static readonly VoiceGender[] GenderOrder =
        [VoiceGender.Male, VoiceGender.Female, VoiceGender.Unknown];

    private readonly BookWorkflow _workflow;
    private readonly IEdgeSpeechProvider _provider;
    private readonly Action<Action> _marshal;
    private readonly IPreviewPlayer _player;

    /// <summary>The saved voice assignment; assignment persistence is a later ticket.</summary>
    private readonly VoiceReference? _savedChoice;

    private bool _refreshing;
    private bool _isStale;
    private string _staleNotice = "";
    private CastingRowViewModel? _selectedRow;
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
            () => !_refreshing && HasImport);
    }

    /// <summary>The live import's presence is the workflow's truth; every casting gate reads it here.</summary>
    private bool HasImport => _workflow.CurrentImport is not null;

    public ObservableCollection<CastingRowViewModel> Rows { get; } = [];

    /// <summary>
    /// The view's single ListBox selection, bound TwoWay to SelectedItem: WPF owns exclusivity
    /// and deselection. Retention assigns it after every rebuild, so a saved choice the catalog
    /// dropped or marked unusable stays the selected row, never by user action.
    /// </summary>
    public CastingRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_selectedRow == value)
                return;
            _selectedRow = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }
    }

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
    /// Refresh is the same Catalog operation every time, run by the workflow: it returns whether
    /// a fresh catalog arrived, the last success was kept stale-marked, or nothing could be kept.
    /// The rows always rebuild from the workflow-held result.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_refreshing || !HasImport)
            return;
        IsRefreshing = true;
        try
        {
            CatalogRefreshResult outcome = await Task.Run(
                () => _workflow.RefreshCatalog(CancellationToken.None)).ConfigureAwait(true);
            _marshal(() =>
            {
                if (outcome.Outcome == CatalogRefreshOutcome.Failed)
                {
                    RefreshFailed?.Invoke($"The voice catalog could not be retrieved: {outcome.FailureMessage}");
                    return;
                }
                if (outcome.Outcome == CatalogRefreshOutcome.KeptStale)
                {
                    IsStale = true;
                    StaleNotice = "The voice catalog could not be refreshed; the list below is the last retrieved catalog. "
                        + outcome.FailureMessage;
                }
                else
                {
                    IsStale = false;
                    StaleNotice = "";
                }
                RebuildRows(_workflow.CurrentCatalog!.Records);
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
        if (!row.IsAvailable || !HasImport)
            return;
        StopPreview();
        int generation = ++_previewGeneration;
        string destination = ConversionWorkspace.PreviewFilePath(
            _workflow.CurrentImport!.WorkRoot, generation, row.VoiceId);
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

    /// <summary>A fresh import owns a new conversion whose preview area starts empty; the
    /// workflow has already reset the cast and the held catalog with the import.</summary>
    public void ResetForNewImport()
    {
        StopPreview();
        Rows.Clear();
        SelectedRow = null;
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
    /// Rebuilds the flat rows: the catalog order inside each fixed gender block, plus the
    /// retained saved-choice row last, so the view's grouping reproduces the fixed gender
    /// headers with "Saved choice" appended. The selection survives every refresh; a saved
    /// choice the catalog dropped or marked unusable stays selected and visible with its
    /// reason, and new use of it stays blocked — never erased.
    /// </summary>
    private void RebuildRows(IReadOnlyList<VoiceCatalogRecord> records)
    {
        VoiceReference? keep = _selectedRow?.Reference ?? _savedChoice;
        List<CastingRowViewModel> rows = records.Select(record => CreateRow(record)).ToList();
        CastingRowViewModel? selected = rows.FirstOrDefault(row => row.Reference == keep);
        CastingRowViewModel? retained = null;
        if (keep is not null && selected is null)
        {
            retained = CreateRow(new VoiceCatalogRecord(
                keep, BuiltIn: false, DisplayName: keep.VoiceId, Description: null,
                VoiceGender.Unknown, VoiceAccent.Unknown, SourceRevision: null,
                Available: false, ProblemReason: "The saved voice is no longer in the service catalog."),
                groupHeaderOverride: "Saved choice");
        }

        Rows.Clear();
        foreach (VoiceGender gender in GenderOrder)
            foreach (CastingRowViewModel row in rows.Where(row => row.Gender == gender))
                Rows.Add(row);
        if (retained is not null)
            Rows.Add(retained);
        SelectedRow = selected ?? retained;
    }

    private CastingRowViewModel CreateRow(VoiceCatalogRecord record, string? groupHeaderOverride = null)
    {
        // The row command references the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            record.Reference, record.DisplayName, record.Gender, record.Accent,
            record.Available, record.ProblemReason, groupHeaderOverride,
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && HasImport);
        return row;
    }
}
