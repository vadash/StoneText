using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// Owns the live book's mutable facts and the one gate over them. One gate covers the whole live
/// book: the import, the analysis (or the restored snapshot characters), the assignments, the
/// casting notes, the accent selection, the catalog the readiness gate reads, the conversion status
/// with its checkpoint flag, and the unfinished conversion offered on disk. Writers hold it across
/// a whole clear, restore, or plan application, so a concurrent reader never observes a
/// half-cleared book: a role list that no longer matches the assignments and readiness that come
/// with it. Readers take one <see cref="BookSnapshot"/> under this gate instead of re-reading per
/// fact, so it can never pair a fact from one state of the book with a fact from another. A
/// conversion settles on whichever thread completed it and clears the book from there, so this
/// gate is the only thing that makes a screen's view of the book coherent.
/// </summary>
internal sealed class BookState
{
    private readonly object _gate = new();
    private readonly ConversionWorkspace _workspace;
    private readonly Func<BookFacts, CastSnapshot> _readCast;
    private readonly BookFacts _facts;

    internal BookState(
        ConversionWorkspace workspace, ConversionStatus initialStatus, Func<BookFacts, CastSnapshot> readCast)
    {
        _workspace = workspace;
        _readCast = readCast;
        _facts = new BookFacts { ConversionStatus = initialStatus };
    }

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
            change(_facts);
    }

    /// <summary>Applies one change under the gate and returns what the change computed.</summary>
    internal T Update<T>(Func<BookFacts, T> change)
    {
        lock (_gate)
            return change(_facts);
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

    /// <summary>The unfinished conversion currently offered, read under the gate.</summary>
    internal UnfinishedConversion? ReadUnfinishedWork()
    {
        lock (_gate)
            return _facts.UnfinishedWork;
    }

    /// <summary>
    /// The freeze facts, read under the gate without deriving the cast. The freeze guard runs before
    /// every mutation, so it must not pay the catalog scans and allocations a whole snapshot costs.
    /// The lock alone cannot decide the refusal: an offered unfinished conversion outranks the
    /// checkpoint in the snapshot's precedence, yet a written checkpoint still freezes the book, so
    /// the guard needs that fact beside it.
    /// </summary>
    internal (BookLock? Lock, bool Checkpointed) ReadLock()
    {
        lock (_gate)
            return (
                BookSnapshot.LockOf(
                    _facts.ConversionStarted, _workspace.IsConversionInFlight, _facts.UnfinishedOffer),
                _facts.ConversionStarted);
    }

    /// <summary>The live conversion status, read under the gate.</summary>
    internal ConversionStatus ReadStatus()
    {
        lock (_gate)
            return _facts.ConversionStatus;
    }

    private BookSnapshot SnapshotCore() => new(
        _facts.Import,
        _facts.Analysis,
        _facts.Catalog,
        _readCast(_facts),
        _facts.ConversionStatus,
        _facts.ConversionStarted,
        _workspace.IsConversionInFlight,
        _facts.UnfinishedOffer,
        _workspace.AnalysisAttempted,
        _workspace.IsAnalysisInFlight);
}

/// <summary>
/// The mutable facts the one book gate guards. Only the import, the analysis, the catalog, the
/// cast, the conversion status, and the unfinished conversion live here; the injected services stay
/// on the workflow.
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
    internal AccentSelection CastingAccents = new(Us: true, Uk: true, Other: false);

    // Keyed by role key, so a rename or preference edit never orphans an assignment; entries of
    // merged-away members are simply never consulted again.
    internal readonly Dictionary<string, CastAssignment> Assignments = new(StringComparer.Ordinal);

    // Per-role user-visible automatic-casting note (a block reason with its remedies). Set when
    // a pass blocks the role or a manual takeover strands it, cleared when the role gains any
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

    // The unfinished conversion currently offered, and the durable record behind it, which the
    // resume path needs for its work tree and snapshot pair. Discovery runs at construction and
    // again whenever a start, resume, or discard settles; the published pair is guarded by the
    // gate.
    internal UnfinishedConversion? UnfinishedWork;
    internal ConversionRecoveryOffer? UnfinishedOffer;
}
