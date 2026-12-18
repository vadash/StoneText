using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// Owns the live book's mutable facts and the one gate over them. One gate covers the whole live
/// book: the import, the analysis (or the restored snapshot characters), the assignments, the
/// casting notes, the accent selection, the catalog the readiness gate reads, the conversion status
/// with its checkpoint flag, the unfinished conversion offered on disk, the single analysis
/// attempt, and the three single-flight run scopes. Writers hold it across a whole clear, restore,
/// or plan application, so a concurrent reader never observes a half-cleared book: a role list
/// that no longer matches the assignments and readiness that come with it. Readers take one
/// <see cref="BookSnapshot"/> under this gate instead of re-reading per fact, so it can never pair a
/// fact from one state of the book with a fact from another. A conversion settles on whichever
/// thread completed it and clears the book from there, so this gate is the only thing that makes a
/// screen's view of the book coherent.
/// The freeze is one predicate: a written checkpoint, a conversion run in flight, or an unfinished
/// offer on disk refuses every book mutation, while the run's own status writes and the offer
/// publication stay writable so the run can settle. <see cref="RequireUnlocked"/> is that
/// predicate's guard. A presentation write goes through <see cref="UpdateIfUnlocked"/> instead: it
/// publishes the unchanged snapshot when the guard refuses, so the row that wrote shows what the
/// book holds rather than catching an exception thrown into a binding.
/// </summary>
internal sealed class BookState
{
    private readonly object _gate = new();
    private readonly Func<BookFacts, CastSnapshot> _readCast;
    private readonly BookFacts _facts;
    private BookSnapshot? _cachedSnapshot;

    internal BookState(ConversionStatus initialStatus, Func<BookFacts, CastSnapshot> readCast)
    {
        _readCast = readCast;
        _facts = new BookFacts { ConversionStatus = initialStatus };
    }

    /// <summary>Raised on the disposing thread once a started analysis run has fully settled.</summary>
    internal event Action? AnalysisSettled;

    /// <summary>Raised on the disposing thread once a started conversion run has fully settled.</summary>
    internal event Action? ConversionSettled;

    /// <summary>
    /// One consistent read of the whole live book, taken under the gate: every screen takes one of
    /// these instead of re-reading the workflow per fact.
    /// </summary>
    internal BookSnapshot Read()
    {
        lock (_gate)
            return SnapshotCore();
    }

    /// <summary>Applies one change to the whole facts bag under the gate.</summary>
    internal void Update(Action<BookFacts> change)
    {
        lock (_gate)
        {
            _cachedSnapshot = null;
            try
            {
                change(_facts);
            }
            finally
            {
                // A change that reads a snapshot mid-mutation must not leave that partial snapshot cached.
                _cachedSnapshot = null;
            }
        }
    }

    /// <summary>Applies one change under the gate and returns what the change computed.</summary>
    internal T Update<T>(Func<BookFacts, T> change)
    {
        lock (_gate)
        {
            _cachedSnapshot = null;
            try
            {
                return change(_facts);
            }
            finally
            {
                // A change that reads a snapshot mid-mutation must not leave that partial snapshot cached.
                _cachedSnapshot = null;
            }
        }
    }

    /// <summary>Reads one value from the whole facts bag under the gate, without changing it.</summary>
    internal T Read<T>(Func<BookFacts, T> read)
    {
        lock (_gate)
            return read(_facts);
    }

    /// <summary>
    /// The catalog revision each held provider's last successful refresh reported, keyed by
    /// provider id. A provider whose catalog is unknown is simply absent, so the identity capture
    /// records it as unpublished rather than borrowing another provider's revision.
    /// </summary>
    internal Dictionary<string, string> ReadCatalogRevisions()
    {
        lock (_gate)
            return new Dictionary<string, string>(_facts.CatalogRevisions, StringComparer.Ordinal);
    }

    /// <summary>The live conversion status, read under the gate.</summary>
    internal ConversionStatus ReadStatus()
    {
        lock (_gate)
            return _facts.ConversionStatus;
    }

    /// <summary>
    /// The freeze guard every book mutation calls, reading the snapshot's own lock precedence
    /// through <see cref="BookSnapshot.LockOf"/>. The guard ranks a written checkpoint first, so a
    /// book frozen beside an offer is refused as frozen rather than as unfinished: only the offer
    /// alone names the way out. The run's own status writes and the offer publication do not pass
    /// through here, because a frozen run must still settle.
    /// </summary>
    internal void RequireUnlocked(string operation)
    {
        lock (_gate)
        {
            BookLock? locked = LockCore();
            if (_facts.ConversionStarted || locked is BookLock.InFlight)
            {
                throw new InvalidOperationException(
                    $"{operation} is not available while a conversion exists or is starting; the book and its cast are frozen.");
            }
            if (locked is BookLock.Unfinished)
            {
                throw new InvalidOperationException(
                    $"{operation} is not available while an unfinished conversion exists; resume it or discard its working data first.");
            }
        }
    }

    /// <summary>
    /// Applies one presentation change under the gate and returns the snapshot published after it.
    /// A frozen book takes nothing, and the returned snapshot is then the unchanged truth. This
    /// publishes instead of throwing because the row that wrote re-reads the live snapshot rather
    /// than catching a binding-time refusal, and because a change the gate refused must leave the
    /// screen showing what the book holds.
    /// </summary>
    internal BookSnapshot UpdateIfUnlocked(Action<BookFacts> change)
    {
        lock (_gate)
        {
            if (LockCore() is not null)
                return SnapshotCore();
            _cachedSnapshot = null;
            try
            {
                change(_facts);
            }
            finally
            {
                // A change that reads a snapshot mid-mutation must not leave that partial snapshot cached.
                _cachedSnapshot = null;
            }
            return SnapshotCore();
        }
    }

    /// <summary>
    /// Claims this conversion's single analysis attempt under the gate. A second claim throws, and
    /// the message branches on whether the attempt left a committed result, so the backstop behind
    /// the disabled Analyze command never calls a completed analysis unclean.
    /// </summary>
    internal void ClaimAnalysisAttempt(string conversionId, bool hasCommittedResult)
    {
        lock (_gate)
        {
            if (!_facts.AnalysisAttempted)
            {
                _facts.AnalysisAttempted = true;
                _cachedSnapshot = null;
                return;
            }
            string outcome = hasCommittedResult
                ? "completed; its review stays until a fresh import"
                : "did not complete cleanly";
            throw new AnalysisFailedException(
                $"Analysis already ran for conversion {conversionId} and {outcome}; import again for a fresh conversion identity.",
                AnalysisFailureKind.WorkerReported);
        }
    }

    /// <summary>
    /// Starts the single-flight analysis run. Exactly one run may be active at a time; a second
    /// begin while one is in flight is a caller bug and throws.
    /// </summary>
    internal RunScope BeginAnalysisRun()
    {
        lock (_gate)
        {
            if (_facts.AnalysisRun is not null)
                throw new InvalidOperationException("An analysis run is already active; one analysis may run at a time.");
            var run = new RunScope(EndAnalysisRun);
            _facts.AnalysisRun = run;
            _cachedSnapshot = null;
            return run;
        }
    }

    /// <summary>Graceful-first cancellation of the active analysis run; a no-op when idle.</summary>
    internal void CancelAnalysis()
    {
        RunScope? run;
        lock (_gate)
            run = _facts.AnalysisRun;
        run?.Cancel();
    }

    /// <summary>
    /// Starts the single-flight conversion run. Exactly one run may be active at a time; a second
    /// begin while one is in flight is a caller bug and throws.
    /// </summary>
    internal RunScope BeginConversionRun()
    {
        lock (_gate)
        {
            if (_facts.ConversionRun is not null)
                throw new InvalidOperationException("A conversion run is already active; one conversion may run at a time.");
            var run = new RunScope(EndConversionRun);
            _facts.ConversionRun = run;
            _cachedSnapshot = null;
            return run;
        }
    }

    /// <summary>Graceful-first cancellation of the active conversion run; a no-op when idle.</summary>
    internal void CancelConversion()
    {
        RunScope? run;
        lock (_gate)
            run = _facts.ConversionRun;
        run?.Cancel();
    }

    /// <summary>
    /// Subscribes a close-drain callback under the gate only while an analysis run is active, so
    /// a run that settles before the subscription never misses its notification.
    /// </summary>
    internal bool TryBeginAnalysisDrain(Action onSettled)
    {
        ArgumentNullException.ThrowIfNull(onSettled);
        void Handler()
        {
            AnalysisSettled -= Handler;
            onSettled();
        }
        lock (_gate)
        {
            if (_facts.AnalysisRun is null)
                return false;
            AnalysisSettled += Handler;
            return true;
        }
    }

    /// <summary>
    /// Subscribes a close-drain callback under the gate only while a conversion run is active, so
    /// a run that settles before the subscription never misses its notification.
    /// </summary>
    internal bool TryBeginConversionDrain(Action onSettled)
    {
        ArgumentNullException.ThrowIfNull(onSettled);
        void Handler()
        {
            ConversionSettled -= Handler;
            onSettled();
        }
        lock (_gate)
        {
            if (_facts.ConversionRun is null)
                return false;
            ConversionSettled += Handler;
            return true;
        }
    }

    private void EndAnalysisRun()
    {
        lock (_gate)
        {
            _facts.AnalysisRun = null;
            _cachedSnapshot = null;
        }
        AnalysisSettled?.Invoke();
    }

    private void EndConversionRun()
    {
        lock (_gate)
        {
            _facts.ConversionRun = null;
            _cachedSnapshot = null;
        }
        ConversionSettled?.Invoke();
    }

    private BookLock? LockCore() =>
        BookSnapshot.LockOf(_facts.ConversionStarted, _facts.ConversionRun is not null, _facts.UnfinishedWork);

    private BookSnapshot SnapshotCore() => _cachedSnapshot ??= new(
        _facts.Import,
        _facts.Analysis,
        _facts.Catalog,
        _readCast(_facts),
        _facts.ConversionStatus,
        _facts.ConversionStarted,
        _facts.ConversionRun is not null,
        _facts.UnfinishedWork,
        _facts.AnalysisAttempted,
        _facts.AnalysisRun is not null,
        _facts.CarryOver,
        _facts.CarriedCast,
        _facts.CarryOverReview);

    /// <summary>
    /// One active run: a scope-owned cancellation source plus the exactly-once settle handshake.
    /// Dispose ends the run once, clears its fact under the gate, raises the owning settled event
    /// on this thread, and disposes the cancellation source.
    /// </summary>
    internal sealed class RunScope : IDisposable
    {
        private readonly Action _onSettled;
        private readonly CancellationTokenSource _cancellation = new();
        private int _disposed;

        internal RunScope(Action onSettled)
        {
            _onSettled = onSettled;
        }

        public CancellationToken Token => _cancellation.Token;

        public bool IsCancellationRequested => _cancellation.IsCancellationRequested;

        public void Cancel()
        {
            try
            {
                _cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                _onSettled();
            }
            finally
            {
                _cancellation.Dispose();
            }
        }
    }
}

/// <summary>
/// The mutable facts the one book gate guards. Only the import, the analysis, the catalog, the
/// cast, the conversion status, the unfinished conversion, the attached carry-over source, its
/// pending review, and the single analysis attempt live here; injected services stay on the workflow.
/// </summary>
internal sealed class BookFacts
{
    internal ImportResult? Import;
    internal AnalysisResult? Analysis;
    internal TtsCatalogResult? Catalog;

    // Each held provider's catalog revision, keyed by provider id, captured with the catalog so a
    // participating provider's synthesis section records its own package revision rather than the
    // concatenation the published catalog carries. Guarded by the gate.
    internal readonly Dictionary<string, string> CatalogRevisions = new(StringComparer.Ordinal);
    internal AccentSelection AccentSelection = new(Us: true, Uk: true, Other: false);

    // The cast round the last changing randomize pass recorded. It starts at 0, meaning no pass
    // has run, and it is an input to every plan, so the same round reproduces the same cast while
    // a press that changes nothing never advances it. Guarded by the gate.
    internal int CastRound;

    // Keyed by role key, so a rename or preference edit never orphans an assignment; entries of
    // merged-away members are simply never consulted again.
    internal readonly Dictionary<string, CastAssignment> Assignments = new(StringComparer.Ordinal);

    // Per-role user-visible randomize note (a block reason with its remedies). Set when a pass
    // blocks the role or a manual takeover strands it, cleared when the role gains any
    // assignment. Keyed by role key like the assignments.
    internal readonly Dictionary<string, string> CastingNotes = new(StringComparer.Ordinal);

    // The frozen character rows restored for a recovered conversion; the cast reads them while
    // Analysis is null, so the saved cast renders without re-running analysis or casting.
    internal IReadOnlyList<SnapshotCharacter> RestoredCharacters = [];

    // The live conversion state: one record holding the phase with its counters, so a phase
    // report can never publish a counter from another report. Guarded by the gate.
    internal ConversionStatus ConversionStatus = null!;
    internal bool ConversionStarted;

    // True once the run's synthesis task has settled, whichever way it settled; export reports
    // read it to tell a still-synthesizing export from a draining one. Written by the run alone.
    internal bool ConversionSynthesisSettled;

    // True once this conversion's single analysis attempt has started. Success, failure, and
    // cancellation all keep it true until a fresh import resets it, so the UI gates the Analyze
    // command on the same truth the workflow enforces.
    internal bool AnalysisAttempted;

    // The analysis and conversion single-flight run scopes, present strictly between a
    // Begin call and the scope's Dispose. Guarded by the gate.
    internal BookState.RunScope? AnalysisRun;
    internal BookState.RunScope? ConversionRun;

    // The unfinished conversion currently offered: the durable record the launch notice is
    // projected from and the resume path reads for its work tree and snapshot pair. Discovery runs
    // at construction and again whenever a start, resume, or discard settles; the record is
    // guarded by the gate.
    internal UnfinishedConversion? UnfinishedWork;

    // The carry-over source the user picked for this import, or null when none is attached. It
    // belongs to one conversion identity and to a book without an analysis, which the attach guard
    // enforces; a fresh import and a whole-book clear drop it, while an analysis keeps it in place.
    internal CarryOverSource? CarryOver;

    // The legacy applied layer stays null during pending review and clears with the book.
    internal CarriedCastLayer? CarriedCast;

    // The candidate review publishes with the successful analysis that built it. It never writes
    // character assignments, and a fresh import or whole-book clear drops it.
    internal CarryOverReview? CarryOverReview;

}
