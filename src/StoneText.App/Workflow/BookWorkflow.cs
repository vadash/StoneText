using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// One valid unfinished conversion the launch screen can offer: the conversion identity, the
/// frozen book name and stem, the committed and total chunk counts claimed by the recovery record,
/// the durable finalization state, and the recorded cleanup problem when the last cleanup could not
/// finish. A finalized offer is cleanup-only: every output and both metadata copies are committed,
/// so Resume removes the conversion's remaining working data and never re-exports or re-synthesizes.
/// <see cref="BookFileName"/> is empty when only the retained finalization marker survived a crash,
/// so the offer is labelled by its stem, or by the conversion identity when no stem survived.
/// Every other offer is resumed by validating each claimed chunk before it reuses one.
/// </summary>
public sealed record ConversionRecoveryOffer(
    string ConversionId,
    string BookFileName,
    string BookStem,
    int CommittedChunks,
    int TotalChunks,
    ConversionFinalizeState FinalizeState = ConversionFinalizeState.None,
    string? CleanupProblem = null)
{
    /// <summary>
    /// The sentence the launch screen shows for this offer: the book it names, what is already
    /// committed, what Resume does for that state, and what Discard always deletes. A marker-only
    /// survivor lost its snapshot, so no book name survives and the conversion identity is the
    /// only name the offer still carries.
    /// </summary>
    public string Notice
    {
        get
        {
            const string discard = "Discard deletes only this conversion's working data.";
            string name = BookFileName.Length > 0
                ? BookFileName
                : BookStem.Length > 0 ? BookStem : ConversionId;
            string head = $"Unfinished conversion: \"{name}\" — ";
            string cleanupProblem = CleanupProblem is { Length: > 0 } problem
                ? "Cleanup could not finish: " + problem + " "
                : "";
            return FinalizeState switch
            {
                ConversionFinalizeState.Finalized => head + "finalized; only cleanup remains. " + cleanupProblem
                    + "Resume removes only this conversion's remaining working data, never the final audio or "
                    + "either metadata copy; " + discard,
                ConversionFinalizeState.Pending => head
                    + $"all {TotalChunks} chunks are committed; finalization is pending. " + cleanupProblem
                    + "Resume writes the missing metadata copy; " + discard,
                _ => CommittedChunks >= TotalChunks
                    ? head + $"all {TotalChunks} chunks are committed. Resume shows the completed speech state; "
                        + discard
                    : head + $"{CommittedChunks} of {TotalChunks} chunks committed. "
                        + "Resume continues only the missing chunks; " + discard,
            };
        }
    }
}

/// <summary>
/// The application-facing book workflow seam used by the UI. One workflow serves one book at a
/// time: it imports a fresh EPUB into an owned work tree under the DATA root, holds the live
/// chapter inclusion state, runs the offline big-model analysis of the included chapters, and
/// owns the cast state: the ordered speaking roles, their manual voice assignments, the
/// reserved-voice rule, and the readiness gate over the voice catalog it holds.
/// Review edits operate on the live analysis: rename, explicit merge, and casting-preference
/// edits replace _analysis with a new ranked result and never re-import or re-run the
/// worker.
/// Neither import nor analysis keeps persisted progress: an interrupted stage is a visible
/// failure, and a new attempt begins at import with a fresh conversion identity.
/// The conversion checkpoint is the one durable boundary: once it is written, the book is frozen
/// for the lifetime of this conversion (until it completes, fails, or is cancelled) and every
/// cast, review, and import state change is refused, while progress remains readable.
/// A conversion runs finalize → clean → complete: after both metadata copies commit, the owned
/// work tree is removed and the book is finished. A completed book never resumes, re-exports, or
/// restarts, and only a fresh import starts another one. A cleanup that cannot finish leaves the
/// conversion cleanup-pending, still offered and still blocking a new book, until a resume or a
/// discard removes the remaining working data.
/// </summary>
public sealed partial class BookWorkflow
{
    // Merged rows keep the worker's three-sample cap, so merged and unmerged rows read the same.
    private const int MaxSamples = 3;

    private readonly ConversionWorkspace _workspace;
    private readonly Func<string> _newConversionId;
    private readonly AnalyzeRun _analyzeRun;
    private readonly TtsProviderRegistry _providers;
    private readonly OutputPolicy _outputPolicy;
    private readonly int _requestedConcurrency;
    private readonly int _exportConcurrency;
    private readonly Func<IOpusPartEncoder> _exportEncoderFactory;
    private readonly Func<IReadOnlyCollection<string>, SynthesisIdentity> _identitySource;

    // One gate over the whole live book: the import, the analysis (or the restored snapshot
    // characters), the assignments, the casting notes, the accent selection, the catalog the
    // readiness gate reads, the conversion status with its checkpoint flag, and the unfinished
    // conversion offered on disk. Writers hold it across a whole clear, restore, or plan
    // application, so a concurrent reader never observes a half-cleared book: a role list that no
    // longer matches the assignments and readiness that come with it. Readers take one
    // BookSnapshot under this gate instead of re-reading per fact. A conversion settles on
    // whichever thread completed it and clears the book from there, so this gate is the only
    // thing that makes a screen's view of the book coherent.
    private readonly object _bookGate = new();

    private ImportResult? _import;
    private AnalysisResult? _analysis;
    private TtsCatalogResult? _catalog;

    // Each held provider's catalog revision, keyed by provider id, captured with the catalog so a
    // participating provider's synthesis section records its own package revision rather than the
    // concatenation the published catalog carries. Guarded by _bookGate.
    private readonly Dictionary<string, string> _catalogRevisions = new(StringComparer.Ordinal);
    private AccentSelection _castingAccents = new(Us: true, Uk: true, Other: false);

    // Keyed by role key, so a rename or preference edit never orphans an assignment; entries of
    // merged-away members are simply never consulted again.
    private readonly Dictionary<string, CastAssignment> _assignments = new(StringComparer.Ordinal);

    // Per-role user-visible automatic-casting note (a block reason with its remedies). Set when
    // a pass blocks the role or a manual takeover strands it, cleared when the role gains any
    // assignment. Keyed by role key like the assignments.
    private readonly Dictionary<string, string> _castingNotes = new(StringComparer.Ordinal);

    // The frozen character rows restored for a recovered conversion; the cast reads them while
    // _analysis is null, so the saved cast renders without re-running analysis or casting.
    private IReadOnlyList<SnapshotCharacter> _restoredCharacters = [];

    // The live conversion state: one record holding the phase with its counters, so a phase
    // report can never publish a counter from another report. Guarded by _bookGate.
    private ConversionStatus _conversionStatus = null!;
    private bool _conversionStarted;

    // True once the run's synthesis task has settled, whichever way it settled; export reports
    // read it to tell a still-synthesizing export from a draining one. Written by the run alone.
    private bool _conversionSynthesisSettled;

    // The unfinished conversion currently offered, and the durable record behind it, which the
    // resume path needs for its work tree and snapshot pair. Discovery runs at construction and
    // again whenever a start, resume, or discard settles; the published pair is guarded by
    // _bookGate.
    private UnfinishedConversion? _unfinishedWork;
    private ConversionRecoveryOffer? _unfinishedOffer;

    public BookWorkflow(string dataRoot, TtsProviderRegistry providers)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, providers)
    {
    }

    /// <summary>
    /// The application wiring: the output policy, synthesis concurrency, and export concurrency
    /// come from configuration once at startup and are frozen into the conversion checkpoint, so
    /// no later slice re-reads settings. The policy must already be the one the startup
    /// configuration produced. The bundled encoder is resolved only when export actually starts,
    /// so a missing FFmpeg pair is a visible export failure.
    /// </summary>
    public BookWorkflow(
        string dataRoot,
        TtsProviderRegistry providers,
        OutputPolicy outputPolicy,
        int requestedConcurrency,
        int exportConcurrency)
        : this(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze,
            providers,
            outputPolicy,
            requestedConcurrency,
            identitySource: null,
            exportConcurrency)
    {
    }

    internal BookWorkflow(string dataRoot)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, TtsProviderRegistry.Empty)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId)
        : this(dataRoot, newConversionId, new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, TtsProviderRegistry.Empty)
    {
    }

    internal BookWorkflow(
        string dataRoot,
        Func<string> newConversionId,
        AnalyzeRun analyzeRun,
        TtsProviderRegistry? providers = null,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        int exportConcurrency = 4,
        Func<IOpusPartEncoder>? exportEncoderFactory = null)
    {
        _workspace = new ConversionWorkspace(dataRoot);
        _newConversionId = newConversionId;
        _analyzeRun = analyzeRun;
        _providers = providers ?? TtsProviderRegistry.Empty;
        // The v1 defaults are the test and legacy values; the application passes configured ones.
        _outputPolicy = outputPolicy ?? OutputPolicy.Create(48000, 7);
        _requestedConcurrency = requestedConcurrency;
        _exportConcurrency = exportConcurrency;
        _exportEncoderFactory = exportEncoderFactory
            ?? (() => new BundledOpusPartEncoder(FfmpegTools.Resolve(AppContext.BaseDirectory)));
        _identitySource = identitySource
            ?? (participating => SynthesisIdentity.Capture(CatalogRevisions(), _providers, participating));
        _conversionStatus = IdleStatus();
        RefreshRecoveryOffers();
    }

    private ConversionStatus IdleStatus() => new(
        ConversionPhase.Idle,
        Stage: null,
        0,
        0,
        0,
        0,
        _requestedConcurrency,
        0,
        false,
        Failure: null,
        0,
        []);

    /// <summary>
    /// One consistent read of the whole live book: the import, the analysis, the catalog, the cast
    /// with its readiness and accent selection, the conversion status, the checkpoint and
    /// in-flight flags, and the unfinished conversion offered on disk. Every screen takes one of
    /// these instead of re-reading the workflow per fact, so it can never pair an import with an
    /// analysis or a cast from a different state of the book. Completing a book clears all of it
    /// on a background thread, and this single read is what makes that clear observable as one
    /// step.
    /// </summary>
    internal BookSnapshot ReadSnapshot()
    {
        lock (_bookGate)
            return SnapshotCore();
    }

    /// <summary>
    /// Sets one chapter's inclusion and returns the snapshot published with the toggle. Inclusion
    /// is a book mutation because a conversion plans its chunks from the included set, so the
    /// checkpoint's freeze covers it. A chapter that is not part of the live import is refused
    /// and nothing changes.
    /// </summary>
    internal BookSnapshot SetChapterIncluded(Chapter chapter, bool included)
    {
        RequireConversionUnlocked("Changing chapter inclusion");
        lock (_bookGate)
        {
            Chapter live = RequireChapter(chapter);
            live.SetIncluded(included);
            return SnapshotCore();
        }
    }

    private Chapter RequireChapter(Chapter chapter) =>
        _import?.Chapters.FirstOrDefault(candidate => ReferenceEquals(candidate, chapter))
        ?? throw new ArgumentException($"Not a chapter of the imported book: {chapter.SourceHref}.", nameof(chapter));

    private BookSnapshot SnapshotCore() => new(
        _import,
        _analysis,
        _catalog,
        ReadCastCore(),
        _conversionStatus,
        _conversionStarted,
        _workspace.IsConversionInFlight,
        _unfinishedOffer,
        _workspace.AnalysisAttempted,
        _workspace.IsAnalysisInFlight);

    /// <summary>Starts the single-flight analysis run owned by the workspace.</summary>
    internal ConversionWorkspace.AnalysisRunScope BeginAnalysisRun() => _workspace.BeginAnalysisRun();

    /// <summary>Graceful-first cancellation of the running analysis; a no-op when idle.</summary>
    public void CancelAnalysis() => _workspace.CancelAnalysis();

    /// <summary>Raised on the run-settling thread once a started analysis has fully settled.</summary>
    public event Action? AnalysisSettled
    {
        add => _workspace.AnalysisSettled += value;
        remove => _workspace.AnalysisSettled -= value;
    }

    /// <summary>Raised on the settling thread once a started conversion has fully settled.</summary>
    public event Action? ConversionSettled
    {
        add => _workspace.ConversionSettled += value;
        remove => _workspace.ConversionSettled -= value;
    }

    /// <summary>Graceful-first cancellation of the running conversion; a no-op when idle.</summary>
    public void CancelConversion() => _workspace.CancelConversion();

    /// <summary>
    /// The checkpoint freezes the book: from the moment a conversion attempt starts, no import,
    /// analysis, review, casting, or catalog change may alter what the attempt plans and
    /// synthesizes. A checkpoint that never lands leaves the state untouched and unlocked.
    /// </summary>
    private void RequireConversionUnlocked(string operation)
    {
        lock (_bookGate)
        {
            if (_conversionStarted || _workspace.IsConversionInFlight)
            {
                throw new InvalidOperationException(
                    $"{operation} is not available while a conversion exists or is starting; the book and its cast are frozen.");
            }
            if (_unfinishedOffer is not null)
            {
                throw new InvalidOperationException(
                    $"{operation} is not available while an unfinished conversion exists; resume it or discard its working data first.");
            }
        }
    }
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.</summary>
internal delegate AnalysisResult AnalyzeRun(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress);
