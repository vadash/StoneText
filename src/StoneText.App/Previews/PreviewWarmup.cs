using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.Previews;

/// <summary>
/// The background warm-up over the preview cache: it fills the missing entries the accent
/// selection admits plus the ones a cast role holds, for the providers whose latest catalog read
/// succeeded, so a click is a hit instead of a recording. It is derived work on derived data:
/// nothing here is book text, nothing touches a conversion's work tree, and a cache that is
/// deleted or partly filled simply costs another pass.
/// <para>
/// A pass runs the synthesis groups beside each other, and inside a group one provider's batch at
/// a time at that provider's usable concurrency, releasing the outgoing provider's resident
/// workers before the next provider starts and keeping the group's last provider's workers warm.
/// Each item yields to a user preview before it starts, re-checks
/// the cache because the user may have filled it, and pauses while a conversion is in flight. A
/// voice the provider rejects alone is skipped and keeps the batch going, and the batch names
/// every voice it skipped once when it ends. A provider-level failure stops that batch, is named
/// once, and keeps what already landed, while the other groups finish; cancellation is silent.
/// Starting while a pass runs remembers the newest request and runs it after the current pass,
/// because an in-flight synthesis is never cancelled.
/// </para>
/// </summary>
internal sealed partial class PreviewWarmup(
    PreviewStore store,
    TtsProviderRegistry providers,
    PreviewWorkPriority priority,
    Func<bool> conversionInFlight,
    Func<CancellationToken, Task> waitForConversionIdle,
    Action<Action> marshal,
    Action<Action>? post = null)
{
    private readonly object _gate = new();
    private readonly Action<Action> _post = post ?? marshal;

    // The pass that owns the pump task right now, and the request queued behind it. The pump task
    // is the one owner of the loop: it starts the queued request when the current pass ends and
    // exits when nothing is queued, so a Stop is a cancellation plus a cleared queue.
    private WarmupRequest? _current;
    private WarmupRequest? _pending;
    private CancellationTokenSource? _cancellation;
    private Task? _pump;
    private int _generation;
    private bool _running;
    private int _completed;
    private int _total;

    /// <summary>
    /// Raised on the marshal context once per provider per pass, with a user-visible line naming
    /// the provider and the failure that stopped it. Entries already committed stay committed.
    /// </summary>
    public event Action<string>? ProviderFailed;

    /// <summary>Raised on the marshal context once for each voice the pass skips, with that
    /// provider-qualified voice and the reason its synthesis failed; a failure that stops the
    /// provider's batch never raises it.</summary>
    public event Action<VoiceReference, string>? VoiceFailed;

    /// <summary>Raised on the marshal context once for each recording the pass commits, with that
    /// provider-qualified voice. An entry a user preview filled during the pass is not a recording
    /// by the pass, so it does not raise this.</summary>
    public event Action<VoiceReference>? VoiceSucceeded;

    /// <summary>Raised on the marshal context once per provider per pass, after that provider's
    /// workers finish, with one line that names every voice the provider skipped; it is absent when
    /// the provider skipped none, and skipped voices are never reported one by one.</summary>
    public event Action<string>? VoicesSkipped;

    /// <summary>Raised on the marshal context whenever the pass's running state or counts moved.</summary>
    public event Action? ProgressChanged;

    /// <summary>True while a pass owns the pump.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _running;
        }
    }

    /// <summary>Entries filled by the current pass, the ones a user preview already filled included.</summary>
    public int Completed
    {
        get
        {
            lock (_gate)
                return _completed;
        }
    }

    /// <summary>The entries the current pass set out to fill; an empty pass ends at once.</summary>
    public int Total
    {
        get
        {
            lock (_gate)
                return _total;
        }
    }

    /// <summary>
    /// Starts one pass over the missing entries the accent selection admits, plus every missing
    /// entry a cast role holds, of the providers whose latest read succeeded. The selection and
    /// the held voices are read from the arguments once, so a pass keeps the scope it started
    /// with. A pass already running keeps its in-flight synthesis: the newest request waits for it
    /// and then runs, so calling this on every refresh never leaves a provider half warmed.
    /// </summary>
    public void Start(
        TtsCatalogResult? catalog,
        IReadOnlyList<string> succeededProviderIds,
        IReadOnlyDictionary<string, string> providerRevisions,
        AccentSelection accents,
        IReadOnlyCollection<VoiceReference> heldVoices)
    {
        WarmupRequest request = Build(catalog, succeededProviderIds, providerRevisions, accents, heldVoices);
        bool started;
        lock (_gate)
        {
            _pending = request;
            started = _pump is null;
            if (started)
            {
                BeginPassCore(request);
                _pending = null;
                _pump = Task.Run(RunPassesAsync);
            }
        }
        // An empty pass ends as soon as the pump runs its first loop; an empty queue on a start
        // still replaced the previous pass's counts, so the caller reads the new totals.
        if (!started)
            return;
        RaiseProgress();
    }

    /// <summary>
    /// Cancels the pass and waits, bounded, for it to finish, so closing the app reaps the
    /// provider children before the preview and conversion drain. The queue is dropped first, so
    /// a queued request never starts. Never throws and is safe when idle or when called twice.
    /// </summary>
    public void Stop()
    {
        Task? pump;
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            _pending = null;
            _generation++;
            _running = false;
            pump = _pump;
            cancellation = _cancellation;
        }
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        if (pump is not null)
        {
            try
            {
                pump.Wait(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // A pass that faulted after its cancellation still stops here: Stop never throws.
            }
        }
        // The stopped pass never publishes its own end, so the stop publishes the idle state.
        RaiseProgress();
    }

    /// <summary>Completes when no pass runs, including one that ended because its list was empty.</summary>
    public Task WaitForIdleAsync()
    {
        lock (_gate)
            return _pump ?? Task.CompletedTask;
    }

    /// <summary>
    /// The one owner of the pass loop: runs the current pass, then the queued request when there
    /// is one, and exits when the queue is empty. The pump task is cleared before it finishes, so a
    /// later Start begins a fresh pump rather than queueing behind a finished one.
    /// </summary>
    private async Task RunPassesAsync()
    {
        try
        {
            while (true)
            {
                WarmupRequest request;
                CancellationTokenSource cancellation;
                int generation;
                lock (_gate)
                {
                    request = _current!;
                    cancellation = _cancellation!;
                    generation = _generation;
                }
                try
                {
                    await RunPassAsync(request, cancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // A stopped pass: cancellation is its own outcome and never a failure line.
                }
                finally
                {
                    cancellation.Dispose();
                }
                bool next;
                bool notify;
                lock (_gate)
                {
                    WarmupRequest? queued = _pending;
                    _pending = null;
                    _current = null;
                    _cancellation = null;
                    next = queued is not null && _generation == generation;
                    // A pass that ended on its own republishes the idle state; a pass a Stop
                    // cancelled does not, because the stop already published it and must not
                    // marshal onto a closing window.
                    notify = !next && _generation == generation;
                    if (next)
                        BeginPassCore(queued!);
                    else
                    {
                        _running = false;
                        _pump = null;
                    }
                }
                if (!next)
                {
                    if (notify)
                        RaiseProgress();
                    return;
                }
                RaiseProgress();
            }
        }
        catch (Exception)
        {
            lock (_gate)
            {
                _current = null;
                _cancellation = null;
                _running = false;
                _pump = null;
            }
            throw;
        }
    }

    /// <summary>
    /// One pass: providers are partitioned into synthesis groups by what each description declares,
    /// with a provider the registry cannot describe in the CPU group, and every non-empty group runs
    /// beside the others. Inside a group the providers run one batch at a time in first-item order,
    /// which is the order of each provider's lowest item index. When a group stops on a failure the
    /// other groups keep going.
    /// </summary>
    private async Task RunPassAsync(WarmupRequest request, CancellationToken cancellation)
    {
        if (request.Items.Count == 0)
            return;
        var order = new List<string>();
        var batches = new Dictionary<string, List<PreviewVoice>>(StringComparer.Ordinal);
        foreach (PreviewVoice voice in request.Items)
        {
            string providerId = voice.Voice.Provider;
            if (!batches.TryGetValue(providerId, out List<PreviewVoice>? batch))
            {
                batch = [];
                batches.Add(providerId, batch);
                order.Add(providerId);
            }
            batch.Add(voice);
        }
        var groups = new Dictionary<SynthesisGroup, List<string>>();
        foreach (string providerId in order)
        {
            SynthesisGroup group = providers.Description(providerId) is { } description
                ? SynthesisGroups.Of(description)
                : SynthesisGroup.Cpu;
            if (!groups.TryGetValue(group, out List<string>? members))
            {
                members = [];
                groups.Add(group, members);
            }
            members.Add(providerId);
        }
        await Task.WhenAll(groups.Values.Select(members => RunGroupAsync(members, batches, cancellation)))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// One synthesis group's serial batches: each provider's items drain as one batch at its width,
    /// then its resident workers are released before the next provider's first request when another
    /// provider remains in the group. The release runs even when the batch failed or the pass was
    /// cancelled, so the next provider starts on a cleared provider, while the group's last
    /// provider keeps its workers warm for later passes.
    /// </summary>
    private async Task RunGroupAsync(
        List<string> providerIds,
        Dictionary<string, List<PreviewVoice>> batches,
        CancellationToken cancellation)
    {
        for (int index = 0; index < providerIds.Count; index++)
        {
            string providerId = providerIds[index];
            try
            {
                await RunLaneAsync(providerId, batches[providerId], LaneWidth(providerId), cancellation)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (index < providerIds.Count - 1)
                    providers.Resolve(providerId)?.ReleaseWorkers();
            }
        }
    }

    /// <summary>
    /// One provider's batch: its own queue pulled by its own workers, so the provider's usable
    /// concurrency is the whole width it gets. A voice the provider rejects alone is skipped and
    /// the lane keeps pulling, while the first provider-level failure is claimed once, names the
    /// provider once, and stops the batch's remaining items; the entries that already landed stay.
    /// After the workers finish, one line names every voice the batch skipped.
    /// </summary>
    private async Task RunLaneAsync(
        string providerId,
        List<PreviewVoice> voices,
        int laneWidth,
        CancellationToken cancellation)
    {
        var lane = new Lane();
        var skipped = new List<(int Index, string VoiceId)>();
        int next = -1;

        async Task WorkerAsync()
        {
            while (!lane.HasFailed)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= voices.Count)
                    return;
                PreviewVoice voice = voices[index];
                ItemOutcome outcome = await RunItemAsync(voice, cancellation).ConfigureAwait(false);
                if (outcome.Kind == ItemOutcomeKind.Skipped)
                {
                    lock (skipped)
                        skipped.Add((index, voice.Voice.VoiceId));
                    continue;
                }
                if (outcome.Kind != ItemOutcomeKind.Failed)
                    continue;
                if (!lane.Fail())
                    return;
                string message = $"Preview warm-up stopped for {providerId}: {outcome.Message}";
                Log.Warning("Preview warm-up stopped for {Provider} after {Completed} of {Total} previews: {Reason}", providerId, Completed, Total, outcome.Message);
                _post(() => ProviderFailed?.Invoke(message));
                return;
            }
        }

        await Task.WhenAll(Enumerable.Range(0, laneWidth).Select(_ => Task.Run(WorkerAsync)))
            .ConfigureAwait(false);
        string[] skippedVoiceIds;
        lock (skipped)
        {
            skippedVoiceIds =
                [.. skipped.OrderBy(entry => entry.Index).Select(entry => entry.VoiceId)];
        }
        if (skippedVoiceIds.Length == 0)
            return;
        string line = $"Preview warm-up skipped {string.Join(", ", skippedVoiceIds)} for {providerId}.";
        Log.Warning("Preview warm-up skipped {Count} previews for {Provider}.", skippedVoiceIds.Length, providerId);
        _post(() => VoicesSkipped?.Invoke(line));
    }

    /// <summary>
    /// The shared item rule: yield to a user preview first, skip an entry the user just filled,
    /// pause while a conversion runs, then record the sentence. A cancellation leaves through the
    /// token; a voice the provider rejects alone comes back as a skip, and any other failure comes
    /// back as its message so the batch can stop and name it.
    /// </summary>
    private async Task<ItemOutcome> RunItemAsync(PreviewVoice voice, CancellationToken cancellation)
    {
        await priority.WaitForUserAsync(cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (store.TryHit(voice, out _))
        {
            // The user's click filled this entry while the pass waited: it is done, not recorded.
            CountCompleted();
            return ItemOutcome.AlreadyFilled;
        }
        while (conversionInFlight())
            await waitForConversionIdle(cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        try
        {
            await Task.Run(() => store.Synthesize(voice, cancellation), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure) when (IsRejectedVoice(failure))
        {
            string reason = failure.Message;
            _post(() => VoiceFailed?.Invoke(voice.Voice, reason));
            return ItemOutcome.Skipped;
        }
        catch (Exception failure)
        {
            return ItemOutcome.Failed(failure.Message);
        }
        CountCompleted();
        _post(() => VoiceSucceeded?.Invoke(voice.Voice));
        return ItemOutcome.Recorded;
    }

    /// <summary>True when the worker reported one of the three categories a batch can continue
    /// past. Every other failure belongs to the provider, so the batch stops.</summary>
    private static bool IsRejectedVoice(Exception failure) =>
        failure is TtsFailedException { Kind: TtsFailureKind.WorkerReported } reported
        && reported.Category is TtsFailureCategory.InvalidRequest
            or TtsFailureCategory.VoiceUnusable
            or TtsFailureCategory.Synthesis;

    /// <summary>
    /// The work one pass covers: catalog records of the providers whose latest read succeeded,
    /// whose provider can run and whose record is available, that the accent selection admits or
    /// a cast role holds, one per voice, with the cache entry that identity names. An entry the
    /// cache already holds is not work, and a duplicate voice across records is recorded once.
    /// </summary>
    private WarmupRequest Build(
        TtsCatalogResult? catalog,
        IReadOnlyList<string> succeededProviderIds,
        IReadOnlyDictionary<string, string> providerRevisions,
        AccentSelection accents,
        IReadOnlyCollection<VoiceReference> heldVoices)
    {
        if (catalog is null)
            return new WarmupRequest([]);
        var succeeded = new HashSet<string>(succeededProviderIds, StringComparer.Ordinal);
        var held = heldVoices.ToHashSet();
        var seen = new HashSet<VoiceReference>();
        var items = new List<PreviewVoice>();
        foreach (VoiceCatalogRecord record in catalog.Records)
        {
            string providerId = record.Reference.Provider;
            if (!succeeded.Contains(providerId) || !record.Available)
                continue;
            if (providers.Description(providerId) is not { Available: true })
                continue;
            // A custom voice never warms up: a reference-clip pool plays its drawn clip as-is,
            // and a Phonon custom row synthesizes on demand, so no recording is ever work here.
            // Built-in rows on the same provider are unaffected.
            if (!record.BuiltIn)
                continue;
            if (!accents.Allows(record.Accent) && !held.Contains(record.Reference))
                continue;
            if (!seen.Add(record.Reference))
                continue;
            string revision = providerRevisions.TryGetValue(providerId, out string? known)
                ? known
                : SynthesisIdentity.UnpublishedRevision;
            PreviewVoice voice;
            try
            {
                voice = store.Describe(record.Reference, revision);
            }
            catch (PreviewUnavailableException)
            {
                // The registry's captured description refused the voice after all; it is not work.
                continue;
            }
            if (store.TryHit(voice, out _))
                continue;
            items.Add(voice);
        }
        return new WarmupRequest(items);
    }

    /// <summary>
    /// A provider's request width for its batch: the usable concurrency it reports, and at least
    /// one worker so a provider that declares no capacity still warms serially.
    /// </summary>
    private int LaneWidth(string providerId) =>
        Math.Max(1, providers.Description(providerId)?.UsableConcurrency ?? 1);

    /// <summary>Sets the new pass's counts and cancellation under the gate; the pump runs it.</summary>
    private void BeginPassCore(WarmupRequest request)
    {
        _generation++;
        _current = request;
        _cancellation = new CancellationTokenSource();
        _completed = 0;
        _total = request.Items.Count;
        _running = true;
    }

    private void CountCompleted()
    {
        lock (_gate)
            _completed++;
        RaiseProgress();
    }

    private void RaiseProgress() => _post(() => ProgressChanged?.Invoke());
}
