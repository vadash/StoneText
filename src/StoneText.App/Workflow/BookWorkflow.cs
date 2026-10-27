using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// One valid unfinished conversion the launch screen can offer: the conversion identity, the
/// frozen book name and stem, the committed and total chunk counts claimed by the recovery record,
/// the durable finalization state, and the recorded cleanup problem when the last cleanup could not
/// finish. A finalized offer is cleanup-only: every output and both metadata copies are committed,
/// so Resume removes the conversion's remaining working data and never re-exports or re-synthesizes.
/// <see cref="BookFileName"/> is empty when only the retained finalization marker survived a crash,
/// so the offer is labelled by its stem. Every other offer is resumed by validating each claimed
/// chunk before it reuses one.
/// </summary>
public sealed record ConversionRecoveryOffer(
    string ConversionId,
    string BookFileName,
    string BookStem,
    int CommittedChunks,
    int TotalChunks,
    ConversionFinalizeState FinalizeState = ConversionFinalizeState.None,
    string? CleanupProblem = null);

/// <summary>
/// The application-facing book workflow seam used by the UI. One workflow serves one book at a
/// time: it imports a fresh EPUB into an owned work tree under the DATA root, holds the live
/// chapter inclusion state, runs the offline big-model analysis of the included chapters, and
/// owns the cast state: the ordered speaking roles, their manual voice assignments, the
/// reserved-voice rule, and the readiness gate over the current non-stale voice catalog.
/// Review edits operate on the live analysis: rename, explicit merge, and casting-preference
/// edits replace CurrentAnalysis with a new ranked result and never re-import or re-run the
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
    private readonly IEdgeSpeechProvider? _edge;
    private readonly OutputPolicy _outputPolicy;
    private readonly int _requestedConcurrency;
    private readonly int _exportConcurrency;
    private readonly Func<IOpusPartEncoder> _exportEncoderFactory;
    private readonly Func<SynthesisIdentity> _identitySource;

    // One gate over the book's cast state: the live analysis (or the restored snapshot
    // characters), the assignments, the casting notes, and the catalog the readiness gate reads.
    // Writers hold it across a whole clear, restore, or plan application, so a concurrent reader
    // never observes a half-cleared book: a role list that no longer matches the assignments and
    // readiness that come with it. Composite readers take one snapshot under this gate instead
    // of re-reading per row. Reentrant, so the single-fact reads may be used inside a writer.
    private readonly object _castGate = new();

    // Keyed by role key, so a rename or preference edit never orphans an assignment; entries of
    // merged-away members are simply never consulted again.
    private readonly Dictionary<string, CastAssignment> _assignments = new(StringComparer.Ordinal);

    // Per-role user-visible automatic-casting note (a block reason with its remedies). Set when
    // a pass blocks the role or a manual takeover strands it, cleared when the role gains any
    // assignment. Keyed by role key like the assignments.
    private readonly Dictionary<string, string> _castingNotes = new(StringComparer.Ordinal);

    private ConversionStatus _conversionStatus = null!;
    private bool _conversionStarted;
    private int _conversionCompletedChunks;
    private int _conversionTotalChunks;
    private int _conversionCompletedParts;
    private int _conversionTotalParts;
    private int _conversionEffectiveConcurrency;
    private bool _conversionConcurrencyCapped;
    private bool _conversionSynthesisSettled;

    // The valid unfinished conversions on disk, newest first, and the one currently offered.
    // Discovery runs at construction and again whenever a start, resume, or discard settles.
    private IReadOnlyList<UnfinishedConversion> _recoveryCandidates = [];
    private UnfinishedConversion? _unfinishedWork;
    private ConversionRecoveryOffer? _unfinishedOffer;

    // The frozen character rows restored for a recovered conversion; CastRoles reads them while
    // CurrentAnalysis is null, so the saved cast renders without re-running analysis or casting.
    private IReadOnlyList<SnapshotCharacter> _restoredCharacters = [];

    public BookWorkflow(string dataRoot, IEdgeSpeechProvider edge)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, edge)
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
        IEdgeSpeechProvider edge,
        OutputPolicy outputPolicy,
        int requestedConcurrency,
        int exportConcurrency)
        : this(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze,
            edge,
            outputPolicy,
            requestedConcurrency,
            identitySource: null,
            exportConcurrency)
    {
    }

    internal BookWorkflow(string dataRoot)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, null)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId)
        : this(dataRoot, newConversionId, new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, null)
    {
    }

    internal BookWorkflow(
        string dataRoot,
        Func<string> newConversionId,
        AnalyzeRun analyzeRun,
        IEdgeSpeechProvider? edge = null,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<SynthesisIdentity>? identitySource = null,
        int exportConcurrency = 4,
        Func<IOpusPartEncoder>? exportEncoderFactory = null)
    {
        _workspace = new ConversionWorkspace(dataRoot);
        _newConversionId = newConversionId;
        _analyzeRun = analyzeRun;
        _edge = edge;
        // The v1 defaults are the test and legacy values; the application passes configured ones.
        _outputPolicy = outputPolicy ?? OutputPolicy.Create(48000, 7);
        _requestedConcurrency = requestedConcurrency;
        _exportConcurrency = exportConcurrency;
        _exportEncoderFactory = exportEncoderFactory
            ?? (() => new BundledOpusPartEncoder(FfmpegTools.Resolve(AppContext.BaseDirectory)));
        _identitySource = identitySource ?? (() => SynthesisIdentity.Capture(CurrentCatalog, _edge, _requestedConcurrency));
        _conversionStatus = IdleStatus();
        RefreshRecoveryOffers();
    }

    private ConversionStatus IdleStatus() => new(
        ConversionPhase.Idle,
        Stage: null,
        string.Empty,
        0,
        0,
        0,
        0,
        _requestedConcurrency,
        0,
        false,
        Failure: null);

    public ImportResult? CurrentImport { get; private set; }

    public AnalysisResult? CurrentAnalysis { get; private set; }

    /// <summary>
    /// The current voice catalog: the last successful retrieval, stale-marked by a failed refresh
    /// that had a success to keep. Null before the first success and after a fresh import.
    /// Staleness never establishes online availability.
    /// </summary>
    public EdgeCatalogResult? CurrentCatalog { get; private set; }

    /// <summary>
    /// True once this conversion's single analysis attempt has started. Success, failure, and
    /// cancellation all keep it true until the next Import resets it, so the UI can gate the
    /// Analyze command on the same truth the workflow enforces.
    /// </summary>
    public bool AnalysisAttempted => _workspace.AnalysisAttempted;

    /// <summary>True strictly between BeginAnalysisRun and the run's settle; the UI's Analyze/Cancel gates read it.</summary>
    public bool IsAnalysisInFlight => _workspace.IsAnalysisInFlight;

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

    /// <summary>The current conversion state; never null. Idle until the first attempt starts.</summary>
    public ConversionStatus ConversionStatus => _conversionStatus;

    /// <summary>
    /// The newest valid unfinished conversion under the DATA root, or null when none exists. Its
    /// presence blocks another book until it is resumed or discarded.
    /// </summary>
    public ConversionRecoveryOffer? UnfinishedConversion => _unfinishedOffer;

    /// <summary>True while any valid unfinished conversion exists on disk.</summary>
    public bool HasUnfinishedConversion => _unfinishedOffer is not null;

    /// <summary>
    /// True once this book's checkpoint was written and cleared again only when the conversion
    /// completes and its work tree is gone. Until then the book stays locked for the lifetime of
    /// this conversion, whatever its outcome.
    /// </summary>
    public bool IsConversionStarted => _conversionStarted;

    /// <summary>True strictly between the start of a conversion attempt and its settle.</summary>
    public bool IsConversionInFlight => _workspace.IsConversionInFlight;

    /// <summary>Raised on the settling thread once a started conversion has fully settled.</summary>
    public event Action? ConversionSettled
    {
        add => _workspace.ConversionSettled += value;
        remove => _workspace.ConversionSettled -= value;
    }

    /// <summary>Graceful-first cancellation of the running conversion; a no-op when idle.</summary>
    public void CancelConversion() => _workspace.CancelConversion();

    /// <summary>
    /// The preview file for one generation of one voice, inside the live import's owned tree. The
    /// generation keeps concurrent preview runs from sharing one file. A workflow with no live
    /// import has no preview area to write into, so the call throws.
    /// </summary>
    public string PreviewFilePath(int generation, string voiceId) =>
        (CurrentImport ?? throw new InvalidOperationException("Nothing to preview: import an EPUB first."))
            .Tree.PreviewFile(generation, voiceId);

    /// <summary>
    /// The checkpoint freezes the book: from the moment a conversion attempt starts, no import,
    /// analysis, review, casting, or catalog change may alter what the attempt plans and
    /// synthesizes. A checkpoint that never lands leaves the state untouched and unlocked.
    /// </summary>
    private void RequireConversionUnlocked(string operation)
    {
        if (_conversionStarted || _workspace.IsConversionInFlight)
        {
            throw new InvalidOperationException(
                $"{operation} is not available while a conversion exists or is starting; the book and its cast are frozen.");
        }
        if (HasUnfinishedConversion)
        {
            throw new InvalidOperationException(
                $"{operation} is not available while an unfinished conversion exists; resume it or discard its working data first.");
        }
    }
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.</summary>
internal delegate AnalysisResult AnalyzeRun(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress);
