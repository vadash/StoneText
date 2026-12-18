using System.ComponentModel;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The screen's background warm-up: the newest completed catalog read, the pass it starts, and the
/// status the screen shows while that pass fills the preview cache. Warm-up is derived work on
/// derived data, so it never changes casting state and never touches a conversion; it starts
/// after the startup catalog refresh, after every later refresh, and when the Casting screen
/// opens, and a user preview goes ahead of it.
/// </summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    private readonly PreviewStore _store;
    private readonly PreviewWorkPriority _priority;
    private readonly PreviewWarmup _warmup;

    // The newest read that returned a catalog, with the providers whose latest read succeeded and
    // their revisions. Opening Casting warms from this, so the pass covers exactly the catalog and
    // keys the picker is showing and never the providers a read that filled nothing named.
    private WarmupSource? _warmupSource;
    // The pass state the last sync published, so the start and end each note once.
    private bool _warmupWasRunning;

    /// <summary>True while the background pass owns the preview cache.</summary>
    public bool IsWarmingUp => _warmup.IsRunning;

    /// <summary>
    /// The pass line, for instance "Preparing previews: 12 of 93.", or empty when no pass runs.
    /// It is derived from the pass's own counts, so it never reports a stale number.
    /// </summary>
    public string WarmupProgressText =>
        _warmup.IsRunning ? $"Preparing previews: {_warmup.Completed} of {_warmup.Total}." : "";

    /// <summary>Completes when no warm-up pass runs, including one that ended because it had no work.</summary>
    public Task WaitForWarmupAsync() => _warmup.WaitForIdleAsync();

    /// <summary>
    /// Cancels the running pass and waits for it, bounded, so closing the app reaps the warm-up's
    /// provider children before the preview and conversion drain. Safe when idle.
    /// </summary>
    public void StopWarmup() => _warmup.Stop();

    /// <summary>
    /// Starts a pass from the newest completed read, for the hook a screen switch calls when
    /// Casting opens. A pass already running absorbs the request instead of duplicating work, and
    /// a newest read with no eligible provider starts nothing.
    /// </summary>
    public void NotifyCastingOpened()
    {
        if (_warmupSource is { } source)
            StartWarmup(source);
    }

    /// <summary>
    /// The warm-up over the store the audition plays from, the registry's captured descriptions,
    /// and the screen's own marshal context. The conversion facts come from the workflow read at
    /// the moment of the check, so the pass always sees the live book rather than a captured one.
    /// </summary>
    private PreviewWarmup CreateWarmup()
    {
        var warmup = new PreviewWarmup(
            _store,
            _providers,
            _priority,
            () => _workflow.ReadSnapshot().ConversionInFlight,
            cancellation => _workflow.WaitForConversionIdleAsync(cancellation),
            _marshal,
            _post);
        warmup.ProviderFailed += message =>
        {
            ReportFailure(message);
            PreviewFailed?.Invoke(message);
        };
        warmup.VoiceFailed += MarkVoiceFailed;
        warmup.VoiceSucceeded += ClearVoiceFailure;
        // The pass names every voice it skipped in one line, so the failure line never repeats a
        // per-voice reason the row already carries. The pass continued, so the line is a warning;
        // the Activity row states the fact without the voice and provider ids it names.
        warmup.VoicesSkipped += message => ReportWarning(
            message,
            "Some preview recordings could not be prepared; the voices stay assignable.");
        warmup.ProgressChanged += SyncWarmupState;
        return warmup;
    }

    /// <summary>
    /// Remembers the newest read and starts its pass when the read returned a catalog. A read with
    /// no catalog clears the source, because nothing in it is eligible for warm-up; every other
    /// read replaces the source even when no provider succeeded, so opening Casting afterwards
    /// warms nothing instead of the providers an earlier read named.
    /// </summary>
    private void RecordCatalogRead(CatalogRead read)
    {
        if (read.Catalog is null)
        {
            _warmupSource = null;
            return;
        }
        var source = new WarmupSource(read.Catalog, read.SucceededProviders, read.ProviderRevisions);
        _warmupSource = source;
        StartWarmup(source);
    }

    /// <summary>
    /// Starts one pass with the scope read at this moment: the screen's accent selection and every
    /// voice a cast role holds. A toggle while the pass runs therefore never rewrites the work it
    /// already queued, and a held voice keeps its audition even when its accent is excluded.
    /// </summary>
    private void StartWarmup(WarmupSource source)
    {
        AccentSelection accents = new(_isUsAccentEnabled, _isUkAccentEnabled, _isOtherAccentsEnabled);
        IReadOnlyCollection<VoiceReference> held =
        [
            .. _workflow.ReadSnapshot().Cast.RoleStates
                .Select(state => state.Assignment?.Voice)
                .OfType<VoiceReference>(),
        ];
        _warmup.Start(
            source.Catalog,
            source.SucceededProviderIds,
            source.ProviderRevisions,
            accents,
            held);
    }

    /// <summary>Republishes the pass status; raised on the marshal context, which is where the screen lives.</summary>
    private void SyncWarmupState()
    {
        bool running = _warmup.IsRunning;
        if (running && !_warmupWasRunning)
            _activity?.Note(
                Activity.ActivityKind.Note,
                Activity.ActivityScope.Casting,
                $"Preparing previews for {_warmup.Total} voices.");
        else if (!running && _warmupWasRunning)
            _activity?.Note(
                Activity.ActivityKind.Note,
                Activity.ActivityScope.Casting,
                $"Previews ready: {_warmup.Completed} of {_warmup.Total}.");
        _warmupWasRunning = running;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWarmingUp)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAccentSelectionEditable)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WarmupProgressText)));
    }

    /// <summary>One completed catalog read: the catalog, the providers that contributed to it,
    /// and each provider's revision, which is the package half of a preview's cache key.</summary>
    private sealed record WarmupSource(
        TtsCatalogResult Catalog,
        IReadOnlyList<string> SucceededProviderIds,
        IReadOnlyDictionary<string, string> ProviderRevisions);
}
