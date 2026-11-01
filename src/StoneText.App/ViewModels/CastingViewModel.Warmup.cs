using System.ComponentModel;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The screen's background warm-up: the last completed catalog read, the pass it starts, and the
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

    // The last read that returned a catalog, with the providers it came from and their
    // revisions. Opening Casting warms from this, so the pass covers exactly the catalog and
    // keys the picker is showing rather than whatever a later failed read left behind.
    private WarmupSource? _warmupSource;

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
    /// Starts a pass from the last completed read, for the hook a screen switch calls when
    /// Casting opens. A pass already running absorbs the request instead of duplicating work.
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
            _marshal);
        warmup.ProviderFailed += message => PreviewFailed?.Invoke(message);
        warmup.ProgressChanged += SyncWarmupState;
        return warmup;
    }

    /// <summary>
    /// Remembers the read warm-up works from and starts its pass. Only a read that returned a
    /// catalog replaces the source: a read with no catalog at all leaves the previous pass's
    /// source in place, because there is nothing new to warm.
    /// </summary>
    private void RecordCatalogRead(CatalogRead read)
    {
        if (read.Catalog is null)
            return;
        var source = new WarmupSource(read.Catalog, read.SucceededProviders, read.ProviderRevisions);
        _warmupSource = source;
        StartWarmup(source);
    }

    private void StartWarmup(WarmupSource source) =>
        _warmup.Start(source.Catalog, source.SucceededProviderIds, source.ProviderRevisions);

    /// <summary>Republishes the pass status; raised on the marshal context, which is where the screen lives.</summary>
    private void SyncWarmupState()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWarmingUp)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WarmupProgressText)));
    }

    /// <summary>One completed catalog read: the catalog, the providers that contributed to it,
    /// and each provider's revision, which is the package half of a preview's cache key.</summary>
    private sealed record WarmupSource(
        TtsCatalogResult Catalog,
        IReadOnlyList<string> SucceededProviderIds,
        IReadOnlyDictionary<string, string> ProviderRevisions);
}
