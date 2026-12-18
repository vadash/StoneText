using Serilog;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;

namespace StoneText.App.Previews;

/// <summary>
/// The casting screen's preview player semantics over one cache and one playback seam: a hit
/// plays at once without synthesis, even while the book is locked; a miss shows Preparing and
/// records the fixed sentence, and under the book lock a miss is refused with the lock's reason
/// and never synthesizes. Strictly one preview at a time: starting another and stopping both
/// cancel the pending synthesis and close the player, and a late reply neither plays nor reports.
/// A decode failure of the entry this audition opened evicts it first, so the next click records
/// it again, then reports the player's failure. Cancellation is its own outcome and never a
/// failure line; a failed synthesis of the user's miss also raises that voice with its reason, so
/// the screen marks the voice without reading the line, while cancellation, a lock refusal, and a
/// playback failure raise only their own outcome. A miss owns the preview work gate for its whole
/// synthesis, so the background warm-up starts no item beside the user's click.
/// </summary>
internal sealed class PreviewAudition
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PreviewAudition>();

    private readonly object _gate = new();

    private readonly PreviewStore _store;
    private readonly TtsProviderRegistry _providers;
    private readonly Func<BookLock?> _bookLock;
    private readonly Func<string, string> _packageRevision;
    private readonly PreviewWorkPriority _priority;
    private readonly IPreviewPlayer _player;
    private readonly Action<Action> _marshal;

    private int _generation;
    private CancellationTokenSource? _cancellation;
    private string? _openedPath;
    private string? _processedPath;
    private VoiceReference? _preparing;
    private VoiceReference? _playing;

    public PreviewAudition(
        PreviewStore store,
        TtsProviderRegistry providers,
        Func<BookLock?> bookLock,
        Func<string, string> packageRevision,
        PreviewWorkPriority priority,
        IPreviewPlayer player,
        Action<Action> marshal)
    {
        _store = store;
        _providers = providers;
        _bookLock = bookLock;
        _packageRevision = packageRevision;
        _priority = priority;
        _player = player;
        _marshal = marshal;
        _player.DecodeFailed += OnDecodeFailed;
        _player.OpenFailed += OnOpenFailed;
    }

    /// <summary>Raised on the marshal context with a user-visible failure line.</summary>
    public event Action<string>? Failed;

    /// <summary>
    /// Raised on the marshal context when a user's missed preview fails to synthesize, carrying the
    /// voice and the synthesizer's reason. It is the structured twin of the line above, so a screen
    /// marks the voice without reading the line. Cancellation, a book-lock refusal, and a playback
    /// failure never raise it.
    /// </summary>
    public event Action<VoiceReference, string>? SynthesisFailed;

    /// <summary>Raised on the marshal context whenever the preparing, playing, or opened state moved.</summary>
    public event Action? StateChanged;

    /// <summary>The voice whose recording is being synthesized, or null when nothing waits on audio.</summary>
    public VoiceReference? Preparing
    {
        get
        {
            lock (_gate)
                return _preparing;
        }
    }

    /// <summary>The voice whose recording is playing, or null when nothing plays.</summary>
    public VoiceReference? Playing
    {
        get
        {
            lock (_gate)
                return _playing;
        }
    }

    public bool IsPreparing(VoiceReference voice) => Preparing == voice;

    /// <summary>
    /// Plays one voice: a cache hit plays at once, a miss synthesizes first. A custom pool
    /// voice plays a drawn reference clip as-is with no synthesis, no cache entry, and no
    /// Preparing, even under the book lock, while an empty pool raises the voice with its
    /// reason beside the failure line and plays nothing. A voice whose provider is absent or
    /// declared unavailable returns silently, because the registry's captured description is
    /// the one availability answer. Stopping first keeps one preview at a time, and every path
    /// that starts playback owns the generation it advances.
    /// </summary>
    public async Task PlayAsync(VoiceReference voice)
    {
        if (_providers.Description(voice.Provider) is not { Available: true })
            return;
        if (CustomPreview.TryHandleCustomVoice(_providers, voice, out string clipPath, out string emptyReason))
        {
            PlayCustomClip(voice, clipPath, emptyReason);
            return;
        }
        PreviewVoice preview = _store.Describe(voice, _packageRevision(voice.Provider));
        Stop();
        if (_store.TryHit(preview, out string path))
        {
            int hitGeneration;
            lock (_gate)
                hitGeneration = _generation;
            PlayEntry(hitGeneration, voice, path);
            return;
        }
        if (_bookLock() is BookLock bookLock)
        {
            string reason = LockReason(bookLock);
            _marshal(() => Failed?.Invoke(reason));
            return;
        }

        var cancellation = new CancellationTokenSource();
        int generation;
        lock (_gate)
        {
            generation = ++_generation;
            _cancellation = cancellation;
            _preparing = voice;
            _playing = null;
            _openedPath = null;
        }
        _marshal(() => StateChanged?.Invoke());
        CancellationToken token = cancellation.Token;
        try
        {
            string committed;
            // The user's miss owns the gate for its whole synthesis, so background warm-up
            // starts no item beside it; a hit needs no gate because it never synthesizes.
            using (_priority.BeginUser())
            {
                committed = await Task.Run(
                    () => _store.Synthesize(preview, token), CancellationToken.None).ConfigureAwait(false);
            }
            PlayEntry(generation, voice, committed);
        }
        catch (OperationCanceledException)
        {
            // A stopped or replaced preview: cancellation is its own outcome, never a failure.
        }
        catch (Exception failure)
        {
            if (IsCurrent(generation))
            {
                _marshal(() =>
                {
                    if (IsCurrent(generation))
                    {
                        SynthesisFailed?.Invoke(voice, failure.Message);
                        Failed?.Invoke($"Voice preview failed: {failure.Message}");
                    }
                });
            }
        }
        finally
        {
            bool cleared = false;
            lock (_gate)
            {
                if (ReferenceEquals(_cancellation, cancellation))
                    _cancellation = null;
                if (_generation == generation && _preparing is not null)
                {
                    _preparing = null;
                    cleared = true;
                }
            }
            cancellation.Dispose();
            if (cleared)
                _marshal(() => StateChanged?.Invoke());
        }
    }
    /// <summary>
    /// Plays the fixed sentence through the current chain with the gap forced to zero: the
    /// recording is processed into a temporary file outside the cache, played through the same
    /// player, and deleted when stopped or replaced. No cache entry is read or written.
    /// </summary>
    public async Task PlayProcessedAsync(
        VoiceReference voice,
        StoneText.App.Conversion.OutputPolicy policy,
        Func<string, string, string> process,
        CancellationToken cancellation)
    {
        if (_providers.Description(voice.Provider) is not { Available: true })
            return;
        if (_bookLock() is BookLock gateLock)
        {
            string reason = LockReason(gateLock);
            _marshal(() => Failed?.Invoke(reason));
            return;
        }
        PreviewVoice preview = _store.Describe(voice, _packageRevision(voice.Provider));
        Stop();
        int generation;
        lock (_gate)
            generation = ++_generation;
        _marshal(() => StateChanged?.Invoke());
        string processed;
        try
        {
            using (_priority.BeginUser())
            {
                processed = await Task.Run(
                    () => _store.SynthesizeProcessed(preview, policy, process), cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception failure)
        {
            if (IsCurrent(generation))
            {
                _marshal(() =>
                {
                    if (IsCurrent(generation))
                    {
                        SynthesisFailed?.Invoke(voice, failure.Message);
                        Failed?.Invoke($"Voice preview failed: {failure.Message}");
                    }
                });
            }
            return;
        }
        lock (_gate)
        {
            if (_generation == generation)
                _processedPath = processed;
            else
                AtomicFile.DeleteQuietly(processed);
        }
        PlayEntry(generation, voice, processed);
    }


    /// <summary>
    /// Stops the preview: every later reply is below the advanced generation, the pending
    /// synthesis is cancelled, and the player closes so the entry's file is released. The cache
    /// entry itself stays, because a recording is retained rather than deleted after playback.
    /// Safe when idle and safe to call twice.
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            _generation++;
            cancellation = _cancellation;
            _cancellation = null;
        }
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _player.Close();
        lock (_gate)
        {
            _preparing = null;
            _playing = null;
            _openedPath = null;
        }
        DeleteProcessed();
        _marshal(() => StateChanged?.Invoke());
    }

    /// <summary>
    /// Plays one custom result the shared helper drew: the clip as-is with no store, no cache
    /// entry, no Preparing, and no work gate, because nothing synthesizes. An empty pool raises
    /// the voice with its reason beside the failure line and plays nothing, like a failed
    /// synthesis of a miss.
    /// </summary>
    private void PlayCustomClip(VoiceReference voice, string clipPath, string emptyReason)
    {
        if (emptyReason.Length != 0)
        {
            Stop();
            _marshal(() =>
            {
                SynthesisFailed?.Invoke(voice, emptyReason);
                Failed?.Invoke($"Voice preview failed: {emptyReason}");
            });
            return;
        }
        Stop();
        int generation;
        lock (_gate)
            generation = _generation;
        PlayEntry(generation, voice, clipPath);
    }

    private bool IsCurrent(int generation)
    {
        lock (_gate)
            return _generation == generation;
    }

    /// <summary>
    /// Opens and starts the committed entry on the marshal context, so a moved preview never
    /// touches the player from a background thread. The playback failure keeps the old player
    /// message; a generation that moved first leaves the entry recorded and plays nothing.
    /// </summary>
    private void PlayEntry(int generation, VoiceReference voice, string path)
    {
        _marshal(() =>
        {
            string? failure;
            Exception? playbackFailure = null;
            lock (_gate)
            {
                if (_generation != generation)
                    return;
                _preparing = null;
                try
                {
                    _player.Open(path);
                    _player.Play();
                    _playing = voice;
                    _openedPath = path;
                    failure = null;
                }
                catch (Exception exception)
                {
                    _playing = null;
                    _openedPath = null;
                    failure = exception.Message;
                    playbackFailure = exception;
                }
            }
            StateChanged?.Invoke();
            if (failure is not null)
                ReportPlaybackFailure(failure, playbackFailure);
        });
    }

    /// <summary>
    /// The new player event: an entry that failed to decode is evicted first, because the file is
    /// derived and a corrupt recording repairs itself on the next click, then the failure is
    /// reported. Only the entry this audition opened is deleted; a stale open's failure is ignored.
    /// </summary>
    private void OnDecodeFailed(string path, string message)
    {
        lock (_gate)
        {
            if (!string.Equals(_openedPath, path, StringComparison.Ordinal))
                return;
            _openedPath = null;
            _playing = null;
        }
        if (string.Equals(_processedPath, path, StringComparison.Ordinal))
            DeleteProcessed();
        else
            _store.Evict(path);
        _marshal(() =>
        {
            StateChanged?.Invoke();
            ReportPlaybackFailure(message);
        });
    }

    private void DeleteProcessed()
    {
        string? processed;
        lock (_gate)
        {
            processed = _processedPath;
            _processedPath = null;
        }
        if (processed is not null)
            AtomicFile.DeleteQuietly(processed);
    }

    /// <summary>
    /// The player's other playback failure: the decode or the device open ran in the background, so
    /// it arrives after the synchronous play path returned. The player drops a failure whose open a
    /// close or a newer open already replaced, so a report always belongs to the preview that is
    /// playing; that preview stops and the failure is reported once. The recording stays, because
    /// only a decode failure makes it worthless.
    /// </summary>
    private void OnOpenFailed(string message)
    {
        bool cleared;
        lock (_gate)
        {
            cleared = _playing is not null;
            if (cleared)
            {
                _playing = null;
                _openedPath = null;
            }
        }
        _marshal(() =>
        {
            if (cleared)
                StateChanged?.Invoke();
            ReportPlaybackFailure(message);
        });
    }

    /// <summary>
    /// Reports one preview that could not play, once, on the marshal context: the screen records
    /// the same line the log carries. The player's failure is never retried here, because a
    /// preview is derived work and the next click starts it again.
    /// </summary>
    private void ReportPlaybackFailure(string reason, Exception? failure = null)
    {
        Log.Warning(failure, "Voice preview playback failed: {Reason}", reason);
        Failed?.Invoke($"Voice preview playback failed: {reason}");
    }

    /// <summary>The refusal line for a locked book, one per lock kind so a new kind can never render empty text.</summary>
    private static string LockReason(BookLock bookLock) => bookLock switch
    {
        BookLock.Unfinished => "Previews are paused while a conversion is unfinished.",
        BookLock.InFlight => "Previews are paused while a conversion is running.",
        BookLock.Checkpointed => "Previews are paused while a conversion checkpoint holds the book.",
        _ => throw new InvalidOperationException($"No preview reason is defined for {bookLock}."),
    };
}
