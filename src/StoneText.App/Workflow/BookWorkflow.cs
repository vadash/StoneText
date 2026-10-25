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
public sealed class BookWorkflow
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
    private string? _snapshotPath;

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
        Failure: null,
        SnapshotPath: null);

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
    /// Freezes the book, synthesizes the committed speech, exports the ready chapters' Opus
    /// parts, writes both exported metadata copies, and finally removes the conversion's owned
    /// work tree so the book is complete. The attempt plans the chunk stream, writes the
    /// checkpoint atomically, and only then starts bounded parallel synthesis; a chapter's export
    /// starts as soon as its last chunk commits, so synthesis for other chapters keeps running.
    /// Finalization commits the metadata only after every planned part is committed, and cleanup
    /// runs after it, uncancellable once started. A cancellation before the checkpoint lands
    /// leaves casting usable and writes nothing; from the moment the checkpoint lands the book is
    /// locked. Failures are typed and name their stage and chunk or part; a cleanup failure leaves
    /// the committed outputs intact and the conversion cleanup-pending. Cancellation is its own
    /// outcome. Both rethrow from here after the status is set.
    /// </summary>
    public async Task StartConversionAsync(CancellationToken cancellation, IProgress<ConversionProgress>? progress = null)
    {
        if (_conversionStarted || _workspace.IsConversionInFlight || HasUnfinishedConversion)
        {
            throw new InvalidOperationException(
                "A conversion already exists for this book; one conversion may run per imported book.");
        }
        ImportResult import = CurrentImport
            ?? throw new InvalidOperationException("Nothing to convert: import an EPUB first.");
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new InvalidOperationException("Nothing to convert: analyze the included chapters first.");
        // The checkpoint freezes one consistent cast: the roles, their assignments, and the
        // readiness that clears them come from a single read, so the frozen snapshot can never
        // pair a role list with an assignment or readiness answer from another state.
        CastSnapshot cast = ReadCastSnapshot();
        CastReadiness readiness = cast.Readiness;
        if (!readiness.Complete)
        {
            throw new InvalidOperationException(
                "The cast is not ready to convert: "
                + string.Join(" ", readiness.Problems.Select(problem => problem.Reason)));
        }
        IEdgeSpeechProvider provider = _edge
            ?? throw new InvalidOperationException("No speech provider is wired into the workflow for synthesis.");

        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            // A token cancelled before the checkpoint leaves no durable state at all, so the
            // conversion never starts and its stage stays null: cancellation is not a failure.
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(new ConversionProgress("chunking", 0, 0));
            SetConversionStage(ConversionStage.Chunking, effectiveConcurrency: 0, concurrencyCapped: false, completed: 0, total: 0);

            IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
                GetIncludedChapters(), analysis, EdgeProvider.ChunkLimitCharacters);
            cancellation.ThrowIfCancellationRequested();

            SynthesisIdentity identity = _identitySource();
            int effectiveConcurrency = Math.Min(_requestedConcurrency, identity.ProviderCapacity);
            bool concurrencyCapped = _requestedConcurrency > identity.ProviderCapacity;
            progress?.Report(new ConversionProgress("checkpoint", 0, chunks.Count));
            SetConversionStage(
                ConversionStage.Checkpoint, effectiveConcurrency, concurrencyCapped, completed: 0, total: chunks.Count);

            ConversionSnapshot snapshot = ConversionSnapshot.Create(
                import, analysis, chunks, readiness, cast.Roles,
                role => cast.StateOf(role)?.Assignment, CastingAccents, identity,
                _requestedConcurrency, effectiveConcurrency, concurrencyCapped, _outputPolicy);
            byte[] snapshotBytes = snapshot.Serialize();
            string snapshotPath = ConversionWorkspace.SnapshotPath(import.WorkRoot);
            try
            {
                AtomicFile.WriteAllBytesAtomic(snapshotPath, snapshotBytes, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The conversion checkpoint could not be written: {ex.Message}");
            }

            _snapshotPath = snapshotPath;
            string snapshotSha256 = AtomicFile.Sha256Hex(snapshotBytes);
            _conversionStarted = true;
            try
            {
                ConversionRecoveryLedger.WriteInitial(
                    ConversionWorkspace.RecoveryPath(import.WorkRoot), import.ConversionId, snapshotSha256);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionFailedException(
                    ConversionStage.Checkpoint, $"The unfinished-conversion record could not be written: {ex.Message}");
            }

            SetConversionStage(ConversionStage.Synthesis, effectiveConcurrency, concurrencyCapped, completed: 0, total: chunks.Count);
            progress?.Report(new ConversionProgress("synthesizing", 0, chunks.Count));

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: snapshot,
                WorkRoot: import.WorkRoot,
                SnapshotSha256: snapshotSha256,
                FrozenIdentity: identity,
                Chunks: chunks,
                SeededChunks: [],
                SeededEntries: [],
                SeededParts: [],
                SynthesisProvider: provider,
                EffectiveConcurrency: effectiveConcurrency,
                ConcurrencyCapped: concurrencyCapped,
                RunCancellation: runCancellation,
                Progress: progress,
                RecoveryPhase: null,
                Finalization: null)).ConfigureAwait(false);
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            SetConversionPhase(ConversionPhase.Cancelled, _conversionStatus.Stage, "cancelled", failure: null);
            throw;
        }
        finally
        {
            // Refresh before Dispose so ConversionSettled observers read the settled disk state.
            RefreshRecoveryOffers();
            // Dispose settles the run once and raises ConversionSettled after the status is final.
            scope.Dispose();
        }
    }

    /// <summary>
    /// Continues the newest valid unfinished conversion without the EPUB or an analysis run. A
    /// finalized conversion — every output and both metadata copies committed — is cleanup-only:
    /// the resume removes its remaining working data and completes the book without restoring the
    /// snapshot, validating chunks, refreshing the catalog, synthesizing, exporting, or
    /// finalizing. Otherwise the snapshot restores the book, cast, accents, naming, and conversion
    /// identity; committed audio is reused only after validation against that frozen identity, and
    /// only the missing chunks are synthesized. Changed requested concurrency is honored within the
    /// current provider capacity while the audio identity and the frozen output policy stay the
    /// snapshot's. Already-recorded parts are re-validated and reused; missing or incomplete
    /// parts are exported again, both metadata copies are written (or confirmed), and the work
    /// tree is then removed. A catalog failure, an unusable assigned voice, or a changed audio
    /// identity stops visibly before any request and keeps the committed chunks. Cancellation
    /// keeps committed work and never commits a late result; a cancellation before cleanup starts
    /// leaves the offer in place.
    /// </summary>
    public async Task ResumeConversionAsync(
        CancellationToken cancellation, IProgress<ConversionProgress>? progress = null)
    {
        if (_workspace.IsConversionInFlight)
        {
            throw new InvalidOperationException(
                "A conversion run is already active; one conversion may run at a time.");
        }
        UnfinishedConversion offered = _unfinishedWork
            ?? throw new InvalidOperationException("No unfinished conversion is available to resume.");
        // A finalized conversion has every output and both metadata copies committed: only its
        // working data can still be removed. This covers a full pair and a marker-only survivor
        // alike, and never consults the provider, snapshot, catalog, encoder, or cast.
        if (offered.FinalizeState == ConversionFinalizeState.Finalized)
        {
            await ResumeCleanupOnlyAsync(offered, cancellation, progress).ConfigureAwait(false);
            return;
        }
        if (offered.Pair is null)
            throw new InvalidOperationException("No unfinished conversion is available to resume.");
        IEdgeSpeechProvider provider = _edge
            ?? throw new InvalidOperationException("No speech provider is wired into the workflow for synthesis.");

        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ConversionRecoveryRecord record = ConversionRecovery.TryLoad(offered.WorkRoot)
                ?? throw new InvalidOperationException(
                    "The unfinished conversion is no longer readable; it may have been discarded.");
            // Mark the book frozen before any fallible work, because the snapshot is the truth from
            // here on even when validation or the catalog stops the resume.
            _snapshotPath = ConversionWorkspace.SnapshotPath(record.WorkRoot);
            _conversionStarted = true;
            RestoreFromSnapshot(record);

            RecoveryValidation validation = ConversionRecovery.ValidateAndRepair(record);
            IReadOnlyList<RecoveryPart> recordedParts = record.Recovery.Parts ?? [];
            ConversionRecovery.WriteRecovery(record, validation.Entries, recordedParts);
            IReadOnlyList<SynthesisChunk> chunks = SnapshotChunks(record.Snapshot);
            var validIndices = validation.Entries.Select(entry => entry.ChunkIndex).ToHashSet();
            SynthesisChunk[] remaining = chunks
                .Where(chunk => !validIndices.Contains(chunk.Index))
                .ToArray();
            _conversionCompletedChunks = validation.Entries.Count;
            _conversionTotalChunks = chunks.Count;

            int providerCapacity = _edge is EdgeProvider edgeProvider
                ? edgeProvider.Describe().UsableConcurrency
                : Math.Min(_requestedConcurrency, EdgeProvider.MaxUsableConcurrency);
            SynthesisIdentity frozen = SnapshotIdentity(record.Snapshot, providerCapacity);
            bool needsSynthesis = remaining.Length > 0;
            int effectiveConcurrency;
            bool concurrencyCapped;
            if (needsSynthesis)
            {
                // The catalog is a blocking worker round-trip; keep it off the caller's thread so
                // the launch screen stays responsive while the offer is being resumed.
                CatalogRefreshResult refresh = await Task.Run(
                    () => RefreshCatalogCore(cancellation), cancellation).ConfigureAwait(false);
                if (refresh.Outcome != CatalogRefreshOutcome.Fresh)
                {
                    throw new ConversionFailedException(
                        ConversionStage.Synthesis,
                        "The voice catalog could not be refreshed before resuming: "
                        + (refresh.FailureMessage ?? "the service is unavailable")
                        + ". The committed audio and the saved cast stay as they are.",
                        remaining[0].Index,
                        remaining[0].ChunkId,
                        remaining[0].Role);
                }

                SynthesisIdentity current = _identitySource();
                if (current.AudioDifference(frozen) is { } difference)
                {
                    throw new ConversionFailedException(
                        ConversionStage.Synthesis,
                        $"The synthesis profile changed since this conversion started: {difference.Field} was "
                        + $"'{difference.Expected}', now '{difference.Actual}'. Restore the original inputs or "
                        + "discard the unfinished conversion.",
                        remaining[0].Index,
                        remaining[0].ChunkId,
                        remaining[0].Role,
                        isMismatch: true);
                }

                RequireUsableVoices(remaining);
                effectiveConcurrency = Math.Min(_requestedConcurrency, current.ProviderCapacity);
                concurrencyCapped = _requestedConcurrency > current.ProviderCapacity;
                SetConversionStage(
                    ConversionStage.Synthesis,
                    effectiveConcurrency,
                    concurrencyCapped,
                    validation.Entries.Count,
                    chunks.Count);
                progress?.Report(new ConversionProgress("synthesizing", validation.Entries.Count, chunks.Count));
            }
            else
            {
                // Every chunk is already committed: nothing will be synthesized, so resume needs
                // no network round-trip. The restored cast reads as unverified until a refresh,
                // and the missing-voice reason is established when speech is actually resumed.
                effectiveConcurrency = Math.Min(_requestedConcurrency, providerCapacity);
                concurrencyCapped = _requestedConcurrency > providerCapacity;
                // No synthesis runs, so no stage report carries these; the settled status must
                // still name the concurrency this resume would have used.
                _conversionEffectiveConcurrency = effectiveConcurrency;
                _conversionConcurrencyCapped = concurrencyCapped;
            }

            using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
            await RunFrozenConversionAsync(new FrozenConversionRequest(
                Snapshot: record.Snapshot,
                WorkRoot: record.WorkRoot,
                SnapshotSha256: record.SnapshotSha256,
                FrozenIdentity: frozen,
                Chunks: chunks,
                SeededChunks: validation.Committed,
                SeededEntries: validation.Entries,
                SeededParts: recordedParts,
                SynthesisProvider: needsSynthesis ? provider : null,
                EffectiveConcurrency: effectiveConcurrency,
                ConcurrencyCapped: concurrencyCapped,
                RunCancellation: runCancellation,
                Progress: progress,
                RecoveryPhase: record.Recovery.Phase,
                Finalization: record.Recovery.Finalization)).ConfigureAwait(false);
        }
        catch (ConversionFailedException failure)
        {
            SetConversionFailure(failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            SetConversionPhase(ConversionPhase.Cancelled, _conversionStatus.Stage, "cancelled", failure: null);
            throw;
        }
        finally
        {
            RefreshRecoveryOffers();
            scope.Dispose();
        }
    }

    /// <summary>
    /// Completes an already-finalized conversion by removing only its remaining owned working
    /// data. No snapshot is restored, no chunk or part is validated, and no catalog, synthesis,
    /// export, or finalization work runs — the committed audio and both metadata copies are never
    /// read or rewritten. Cancellation before any deletion leaves the phase and the offer
    /// untouched, and a failure names the cleanup stage while the offer stays in place.
    /// </summary>
    private async Task ResumeCleanupOnlyAsync(
        UnfinishedConversion work, CancellationToken cancellation, IProgress<ConversionProgress>? progress)
    {
        cancellation.ThrowIfCancellationRequested();
        ConversionWorkspace.ConversionRunScope scope = _workspace.BeginConversionRun();
        try
        {
            _conversionStarted = true;
            _snapshotPath = work.Pair is null ? null : ConversionWorkspace.SnapshotPath(work.WorkRoot);
            _conversionCompletedChunks = work.CommittedChunks;
            _conversionTotalChunks = work.TotalChunks;
            // Finalization committed every planned part, so the recorded parts are both the
            // completed and the total count the settled line reports. A marker-only survivor kept
            // that record even though its snapshot is gone.
            int finalParts = work.Pair?.Recovery.Parts?.Count ?? 0;
            if (work.Pair is null && ConversionRecovery.TryLoadCleanupMarker(work.WorkRoot) is { } marker)
                finalParts = marker.Recovery.Parts?.Count ?? 0;
            _conversionCompletedParts = finalParts;
            _conversionTotalParts = finalParts;
            SetConversionPhase(ConversionPhase.Cleaning, ConversionStage.Cleanup, "cleaning", failure: null);
            progress?.Report(new ConversionProgress("cleaning", work.TotalChunks, work.TotalChunks));
            // The delete itself is never cancelled: a half-deleted tree only leaves residue the
            // next attempt has to remove anyway, and the committed outputs are already final.
            await Task.Run(() => ConversionCleanup.Run(work.WorkRoot, _workspace.WorkParent), CancellationToken.None)
                .ConfigureAwait(false);
            CompleteBook();
            progress?.Report(new ConversionProgress(
                "completed",
                _conversionStatus.CompletedChunks,
                _conversionStatus.TotalChunks,
                _conversionStatus.CompletedParts,
                _conversionStatus.TotalParts));
        }
        catch (ConversionCleanupException ex)
        {
            ConversionCleanup.RecordFailure(work.WorkRoot, ex.Message);
            var failure = new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            SetConversionFailure(failure);
            throw failure;
        }
        catch (OperationCanceledException)
        {
            // Nothing was deleted: keep the phase exactly as it was and leave the offer in place.
            throw;
        }
        finally
        {
            RefreshRecoveryOffers();
            scope.Dispose();
        }
    }

    /// <summary>
    /// Runs one frozen conversion through its full lifecycle: optional bounded synthesis, the
    /// overlapping chapter export, the metadata finalization, and finally the removal of the
    /// conversion's owned work tree. Every chunk, part, and cleaning step is reported; export
    /// failures win over the cancellation they cause in synthesis, a cancelled run keeps its
    /// committed work without finalizing, and a started cleanup always runs to its end.
    /// </summary>
    private async Task RunFrozenConversionAsync(FrozenConversionRequest request)
    {
        (
            ConversionSnapshot snapshot,
            string workRoot,
            string snapshotSha256,
            SynthesisIdentity frozenIdentity,
            IReadOnlyList<SynthesisChunk> chunks,
            IReadOnlyList<CommittedChunk> seededChunks,
            IReadOnlyList<RecoveryChunk> seededEntries,
            IReadOnlyList<RecoveryPart> seededParts,
            IEdgeSpeechProvider? synthesisProvider,
            int effectiveConcurrency,
            bool concurrencyCapped,
            CancellationTokenSource runCancellation,
            IProgress<ConversionProgress>? progress,
            string? recoveryPhase,
            RecoveryFinalization? finalization) = request;
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        _conversionTotalParts = plan.TotalParts;
        _conversionCompletedParts = 0;
        _conversionSynthesisSettled = synthesisProvider is null;
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkspace.RecoveryPath(workRoot),
            snapshot.ConversionId,
            snapshotSha256,
            seededEntries,
            seededParts,
            recoveryPhase,
            finalization);

        IOpusPartEncoder encoder;
        try
        {
            encoder = _exportEncoderFactory();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ConversionFailedException(ConversionStage.Export, ex.Message);
        }

        using (encoder)
        {
            var export = new ConversionExportRun(
                snapshot,
                plan,
                workRoot,
                _workspace.BooksParent,
                encoder,
                _exportConcurrency,
                recovery,
                runCancellation,
                completed => OnPartsCommitted(completed, chunks.Count, progress));
            export.SeedCommitted(seededChunks);

            ConversionRun? run = null;
            if (synthesisProvider is not null)
            {
                Dictionary<string, VoiceReference> voices = snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => new VoiceReference(assignment.Provider, assignment.VoiceId),
                    StringComparer.Ordinal);
                run = new ConversionRun(
                    synthesisProvider,
                    chunks,
                    voices,
                    workRoot,
                    recovery,
                    frozenIdentity,
                    _identitySource,
                    effectiveConcurrency,
                    runCancellation,
                    committed => OnChunkCommitted(
                        committed, export, effectiveConcurrency, concurrencyCapped, chunks.Count, progress));
            }

            if (run is null)
            {
                SetConversionPhase(
                    ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
                progress?.Report(new ConversionProgress(
                    "exporting", chunks.Count, chunks.Count, 0, plan.TotalParts));
            }

            Task? synthesis = run?.RunAsync();
            recovery.BeginExport();
            Task exportTask = export.RunAsync();
            if (synthesis is null)
                export.SettleSynthesis();

            Exception? synthesisError = null;
            if (synthesis is not null)
            {
                try
                {
                    await synthesis.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    synthesisError = ex;
                }
                _conversionSynthesisSettled = true;
                export.SettleSynthesis();
                if (synthesisError is null)
                {
                    SetConversionPhase(
                        ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
                    progress?.Report(new ConversionProgress(
                        "exporting", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
                }
            }

            Exception? exportError = null;
            try
            {
                await exportTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                exportError = ex;
            }

            if (export.Failure is { } exportFailure)
                throw exportFailure;
            if (exportError is not null)
            {
                throw new ConversionFailedException(
                    ConversionStage.Export, $"The export stopped unexpectedly: {exportError.Message}");
            }
            if (synthesisError is not null)
                throw synthesisError;

            _conversionCompletedChunks = chunks.Count;
            _conversionCompletedParts = export.CompletedParts;
            // A cancelled run keeps its committed work and never finalizes a book the user stopped.
            runCancellation.Token.ThrowIfCancellationRequested();
            SetConversionPhase(
                ConversionPhase.Finalizing, ConversionStage.Finalize, StageLabel(ConversionStage.Finalize), failure: null);
            progress?.Report(new ConversionProgress(
                "finalizing", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            ConversionFinalization.Run(snapshot, plan, _workspace.BooksParent, recovery);
            SetConversionPhase(
                ConversionPhase.Finalized, ConversionStage.Finalize, "finalized", failure: null);
            progress?.Report(new ConversionProgress(
                "finalized", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));

            // Cleanup is not cancellable: the run's token was honoured before finalization, and a
            // delete that stopped midway would only leave residue. Started deletion runs to its
            // end, so the book either completes or names exactly why it could not.
            SetConversionPhase(
                ConversionPhase.Cleaning, ConversionStage.Cleanup, "cleaning", failure: null);
            progress?.Report(new ConversionProgress(
                "cleaning", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
            try
            {
                ConversionCleanup.Run(workRoot, _workspace.WorkParent);
            }
            catch (ConversionCleanupException ex)
            {
                ConversionCleanup.RecordFailure(workRoot, ex.Message);
                throw new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            }

            CompleteBook();
            progress?.Report(new ConversionProgress(
                "completed", chunks.Count, chunks.Count, export.CompletedParts, plan.TotalParts));
        }
    }

    /// <summary>
    /// Settles a conversion whose work tree is gone: the book's import, analysis, cast, and
    /// recovery state are cleared so a fresh book can be imported, and the completed status keeps
    /// the counts and concurrency the run reported so the settled line stays truthful.
    /// </summary>
    private void CompleteBook()
    {
        int completedChunks = _conversionCompletedChunks;
        int totalChunks = _conversionTotalChunks;
        int completedParts = _conversionCompletedParts;
        int totalParts = _conversionTotalParts;
        int effectiveConcurrency = _conversionEffectiveConcurrency;
        bool concurrencyCapped = _conversionConcurrencyCapped;
        ResetBookState();
        _conversionStatus = new ConversionStatus(
            ConversionPhase.Completed,
            Stage: null,
            "completed",
            completedChunks,
            totalChunks,
            completedParts,
            totalParts,
            _requestedConcurrency,
            effectiveConcurrency,
            concurrencyCapped,
            Failure: null,
            SnapshotPath: null);
    }

    private void OnChunkCommitted(
        CommittedChunk committed,
        ConversionExportRun export,
        int effectiveConcurrency,
        bool concurrencyCapped,
        int totalChunks,
        IProgress<ConversionProgress>? progress)
    {
        int completed = Interlocked.Increment(ref _conversionCompletedChunks);
        SetConversionStage(ConversionStage.Synthesis, effectiveConcurrency, concurrencyCapped, completed, totalChunks);
        export.ChunkCommitted(committed);
        progress?.Report(new ConversionProgress(
            "synthesizing",
            completed,
            totalChunks,
            Volatile.Read(ref _conversionCompletedParts),
            Volatile.Read(ref _conversionTotalParts)));
    }

    private void OnPartsCommitted(int completed, int totalChunks, IProgress<ConversionProgress>? progress)
    {
        Volatile.Write(ref _conversionCompletedParts, completed);
        bool synthesisSettled = Volatile.Read(ref _conversionSynthesisSettled);
        if (synthesisSettled && completed < _conversionTotalParts)
        {
            SetConversionPhase(
                ConversionPhase.Exporting, ConversionStage.Export, StageLabel(ConversionStage.Export), failure: null);
        }
        progress?.Report(new ConversionProgress(
            synthesisSettled ? "exporting" : "synthesizing",
            Volatile.Read(ref _conversionCompletedChunks),
            totalChunks,
            completed,
            _conversionTotalParts));
    }

    /// <summary>
    /// Sets the settled failure phase. A cleanup failure is not a lost conversion — every output
    /// and both metadata copies are committed — so it reads as cleanup pending and the offer stays
    /// in place; every other stage reads as a failed attempt.
    /// </summary>
    private void SetConversionFailure(ConversionFailedException failure)
    {
        if (failure.Stage == ConversionStage.Cleanup)
        {
            SetConversionPhase(
                ConversionPhase.CleanupPending, failure.Stage, "cleanup pending", ToFailure(failure));
            return;
        }
        SetConversionPhase(ConversionPhase.Failed, failure.Stage, "failed", ToFailure(failure));
    }

    private static ConversionFailure ToFailure(ConversionFailedException failure) =>
        new(
            failure.Stage,
            StageLabel(failure.Stage),
            failure.ChunkIndex,
            failure.ChunkId,
            failure.Role,
            failure.Reason,
            failure.ChapterSpineIndex,
            failure.PartFileName);

    /// <summary>
    /// Discards the offered unfinished conversion's owned work tree. It removes only the remaining
    /// owned working data — never the committed final audio, the two metadata copies, the source
    /// EPUB, custom voices, or other books — and never follows a reparse point. The in-session book
    /// state resets to an unimported idle state, and a failed delete propagates a
    /// <see cref="ConversionCleanupException"/> that leaves the offer and its import block in place.
    /// </summary>
    public void DiscardUnfinishedConversion()
    {
        if (_workspace.IsConversionInFlight)
        {
            throw new InvalidOperationException(
                "The unfinished conversion cannot be discarded while its conversion run is in flight; cancel it first.");
        }
        UnfinishedConversion work = _unfinishedWork
            ?? throw new InvalidOperationException("There is no unfinished conversion to discard.");
        ConversionCleanup.Run(work.WorkRoot, _workspace.WorkParent);
        ResetBookState();
        RefreshRecoveryOffers();
    }

    private void RefreshRecoveryOffers()
    {
        _recoveryCandidates = ConversionRecovery.Discover(_workspace.WorkParent);
        if (_recoveryCandidates.Count == 0)
        {
            _unfinishedWork = null;
            _unfinishedOffer = null;
            return;
        }
        _unfinishedWork = _recoveryCandidates[0];
        _unfinishedOffer = new ConversionRecoveryOffer(
            _unfinishedWork.ConversionId,
            _unfinishedWork.BookFileName,
            _unfinishedWork.BookStem,
            _unfinishedWork.CommittedChunks,
            _unfinishedWork.TotalChunks,
            _unfinishedWork.FinalizeState,
            _unfinishedWork.CleanupProblem);
    }

    private void RestoreFromSnapshot(ConversionRecoveryRecord record)
    {
        ConversionSnapshot snapshot = record.Snapshot;
        // The restored cast is published as one write: the roles (now the snapshot characters),
        // their assignments, and the notes land together, so no reader pairs a role list with the
        // previous book's assignments.
        lock (_castGate)
        {
            CurrentImport = ConversionRecovery.RestoreImport(record);
            CurrentAnalysis = null;
            CurrentCatalog = null;
            _restoredCharacters = snapshot.Characters;
            _assignments.Clear();
            foreach (SnapshotAssignment assignment in snapshot.Assignments)
            {
                _assignments[assignment.Role] = new CastAssignment(
                    new VoiceReference(assignment.Provider, assignment.VoiceId),
                    string.Equals(assignment.Provenance, "manual", StringComparison.Ordinal)
                        ? VoiceProvenance.Manual
                        : VoiceProvenance.Automatic);
            }
            _castingNotes.Clear();
            CastingAccents = new AccentSelection(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other);
        }
        _conversionCompletedChunks = 0;
        _conversionTotalChunks = snapshot.Chunks.Count;
        _conversionCompletedParts = 0;
        _conversionTotalParts = 0;
        _conversionEffectiveConcurrency = 0;
        _conversionConcurrencyCapped = false;
        _conversionSynthesisSettled = false;
        _conversionStatus = IdleStatus();
    }

    private void ResetBookState()
    {
        // The cast clears under its gate: a conversion completes on a background thread, so a
        // reader on the UI thread must observe the whole cast before the clear or none of it
        // after it, never a role list that disagrees with its assignments and readiness.
        lock (_castGate)
        {
            CurrentImport = null;
            CurrentAnalysis = null;
            CurrentCatalog = null;
            _assignments.Clear();
            _castingNotes.Clear();
            _restoredCharacters = [];
            CastingAccents = new AccentSelection(Us: true, Uk: true, Other: false);
        }
        _conversionStarted = false;
        _snapshotPath = null;
        _conversionCompletedChunks = 0;
        _conversionTotalChunks = 0;
        _conversionCompletedParts = 0;
        _conversionTotalParts = 0;
        _conversionEffectiveConcurrency = 0;
        _conversionConcurrencyCapped = false;
        _conversionSynthesisSettled = false;
        _conversionStatus = IdleStatus();
    }

    private void RequireUsableVoices(IReadOnlyList<SynthesisChunk> remaining)
    {
        lock (_castGate)
        {
            foreach (SynthesisChunk chunk in remaining)
            {
                _assignments.TryGetValue(chunk.Role, out CastAssignment? assignment);
                VoiceReference? voice = assignment?.Voice;
                VoiceCatalogRecord? record = voice is null
                    ? null
                    : CurrentCatalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
                if (voice is not null && record is { Available: true })
                    continue;

                string roleName = CastRolesCore(CurrentAnalysis)
                    .FirstOrDefault(role => role.RoleKey == chunk.Role)?.DisplayName ?? chunk.Role;
                string reason = voice is null
                    ? $"{roleName} has no saved voice for synthesis."
                    : record is null
                        ? $"{roleName} has no usable voice for synthesis: {voice.VoiceId} is not in the current voice catalog."
                        : $"{roleName} has no usable voice for synthesis: {voice.VoiceId} is unavailable ({record.ProblemReason ?? "the service marks it unusable"}).";
                throw new ConversionFailedException(
                    ConversionStage.Synthesis,
                    reason + " The saved assignment stays selected; restore the voice or discard the unfinished conversion.",
                    chunk.Index,
                    chunk.ChunkId,
                    chunk.Role,
                    TtsFailureCategory.VoiceUnusable);
            }
        }
    }

    private CatalogRefreshResult RefreshCatalogCore(CancellationToken cancellation)
    {
        IEdgeSpeechProvider provider = _edge
            ?? throw new InvalidOperationException("No Edge provider is wired into the workflow for catalog refresh.");
        try
        {
            EdgeCatalogResult fresh = provider.Catalog(cancellation);
            lock (_castGate)
                CurrentCatalog = fresh;
            return new CatalogRefreshResult(CatalogRefreshOutcome.Fresh, null);
        }
        catch (EdgeFailedException failure)
        {
            lock (_castGate)
            {
                if (CurrentCatalog is null)
                    return new CatalogRefreshResult(CatalogRefreshOutcome.Failed, failure.Message);
                CurrentCatalog = CurrentCatalog.AsStale();
            }
            return new CatalogRefreshResult(CatalogRefreshOutcome.KeptStale, failure.Message);
        }
    }

    private static SynthesisIdentity SnapshotIdentity(ConversionSnapshot snapshot, int providerCapacity) =>
        new(
            snapshot.Synthesis.ProviderId,
            snapshot.Synthesis.ChunkLimitCharacters,
            snapshot.Synthesis.Profile,
            snapshot.Synthesis.PackageRevision,
            snapshot.Synthesis.RuntimeRevision,
            providerCapacity);

    private static SynthesisChunk[] SnapshotChunks(ConversionSnapshot snapshot) =>
        snapshot.Chunks
            .Select(chunk => new SynthesisChunk(
                chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256))
            .ToArray();

    private static string StageLabel(ConversionStage stage) => stage switch
    {
        ConversionStage.Chunking => "chunking text",
        ConversionStage.Checkpoint => "writing the conversion checkpoint",
        ConversionStage.Export => "exporting chapter parts",
        ConversionStage.Finalize => "finalizing the book",
        ConversionStage.Cleanup => "cleanup",
        _ => "synthesizing speech",
    };

    private void SetConversionStage(
        ConversionStage stage, int effectiveConcurrency, bool concurrencyCapped, int completed, int total)
    {
        _conversionEffectiveConcurrency = effectiveConcurrency;
        _conversionConcurrencyCapped = concurrencyCapped;
        _conversionCompletedChunks = completed;
        _conversionTotalChunks = total;
        SetConversionPhase(ConversionPhase.Synthesizing, stage, StageLabel(stage), failure: null);
    }

    private void SetConversionPhase(
        ConversionPhase phase, ConversionStage? stage, string stageLabel, ConversionFailure? failure) =>
        _conversionStatus = new ConversionStatus(
            phase,
            stage,
            stageLabel,
            _conversionCompletedChunks,
            _conversionTotalChunks,
            _conversionCompletedParts,
            _conversionTotalParts,
            _requestedConcurrency,
            _conversionEffectiveConcurrency,
            _conversionConcurrencyCapped,
            failure,
            _snapshotPath);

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

    public ImportResult Import(string epubPath)
    {
        RequireConversionUnlocked("Import");
        if (!File.Exists(epubPath))
            throw new ImportFailedException($"EPUB file not found: {epubPath}");

        string originalFileName = Path.GetFileName(epubPath);
        string stem = SafeStem.FromFileName(originalFileName);
        string conversionId = _newConversionId();
        string workRoot = _workspace.CreateConversionTree(conversionId);

        // A failed extraction keeps the owned work tree: only this conversion's disposable work is
        // affected, and discarding owned work belongs to the later conversion-lifecycle tickets.
        IReadOnlyList<Chapter> chapters = EpubImporter.Import(epubPath, ConversionWorkspace.ExtractionDirectory(workRoot));
        string sourceSha256 = AtomicFile.Sha256HexOfFile(epubPath);
        var result = new ImportResult(conversionId, originalFileName, stem, workRoot, chapters, sourceSha256);
        // Analysis belongs to one conversion: a fresh import drops the previous result; the
        // workspace resets the attempt gate when the fresh work tree is created.
        // The cast belongs to one conversion too: choices, roles, the held catalog, and the
        // automatic-casting notes reset with the analysis state they were built from. One write
        // under the cast gate, so a screen never renders the old roles against a cleared cast.
        lock (_castGate)
        {
            CurrentImport = result;
            CurrentAnalysis = null;
            CurrentCatalog = null;
            _assignments.Clear();
            _castingNotes.Clear();
            _restoredCharacters = [];
            CastingAccents = new AccentSelection(true, true, false);
        }
        _conversionStatus = IdleStatus();
        return result;
    }

    /// <summary>
    /// The prepared included-chapter text: included chapters in spine order with their exact text.
    /// Excluded chapters appear nowhere in this list.
    /// </summary>
    public IReadOnlyList<Chapter> GetIncludedChapters() =>
        CurrentImport?.Chapters.Where(chapter => chapter.Included).ToArray() ?? [];

    /// <summary>
    /// Analyzes the included chapters with the bundled offline big-model worker and returns the
    /// ranked review result. Exactly one bundled worker process runs, it has exited before this
    /// returns, and any failure — missing assets, protocol faults, worker exit, cancellation — is
    /// a visible AnalysisFailedException with no partial or persisted result. A new attempt after
    /// a failure restarts at import with a fresh conversion identity.
    /// </summary>
    public AnalysisResult Analyze(CancellationToken cancellationToken = default, IProgress<WorkerProtocol.AnalysisProgress>? progress = null)
    {
        RequireConversionUnlocked("Analysis");
        ImportResult import = CurrentImport
            ?? throw new AnalysisFailedException("Nothing to analyze: import an EPUB first.", AnalysisFailureKind.WorkerReported);
        _workspace.EnsureAttemptAllowed(import.ConversionId, CurrentAnalysis is not null);
        IReadOnlyList<Chapter> included = GetIncludedChapters();
        if (included.Count == 0)
        {
            _workspace.MarkAttempted();
            throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);
        }

        _workspace.MarkAttempted();
        AnalysisJob job = WorkerAssets.CreateJob(import, included);
        AnalysisResult result = _analyzeRun(job, cancellationToken, progress);
        // The roles and the assignments they are keyed against publish together: the analysis's
        // back and the previous book's voices are never visible at the same time.
        lock (_castGate)
            CurrentAnalysis = result;
        return result;
    }

    /// <summary>
    /// Renames one review character's display name. The stable identity, aliases, passage
    /// count, samples, and chapter spans stay unchanged, and the canonical ranking orders by
    /// identity, so a rename reorders nothing. An unknown id is refused and leaves the review
    /// state untouched; narrator and unknown-speaker roles are not review characters.
    /// </summary>
    public AnalysisResult RenameCharacter(string characterId, string displayName)
    {
        RequireConversionUnlocked("Renaming a character");
        lock (_castGate)
        {
            CharacterReview character = RequireCharacter(characterId);
            CurrentAnalysis = CurrentAnalysis!.WithCharacters(
                CurrentAnalysis.Characters.Select(row =>
                    row.CharacterId == characterId ? character with { DisplayName = displayName } : row));
            return CurrentAnalysis;
        }
    }

    /// <summary>
    /// Explicitly combines two or more review characters the user recognizes as one. The
    /// surviving identity is the smallest original identity; the merged row unites the aliases,
    /// sums the members' dialogue-passage counts (already-mapped passages are never recounted),
    /// keeps every source span, and records every original identity in OriginalIds so the later
    /// snapshot knows what was combined. Each original's raw pronoun evidence and explicit
    /// override stay recorded, so disagreeing suggestions and override collisions remain
    /// visible and one deliberate choice can still replace them. Member unions follow
    /// stable-identity order, so call order is irrelevant. Refusals (fewer than two distinct
    /// ids, or an id that is not a current review character) leave the review state untouched.
    /// </summary>
    public AnalysisResult MergeCharacters(params string[]? characterIds)
    {
        RequireConversionUnlocked("Merging characters");
        lock (_castGate)
            return MergeCharactersCore(characterIds);
    }

    private AnalysisResult MergeCharactersCore(string[]? characterIds)
    {
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new ArgumentException("Nothing to merge: analysis has not run for this conversion.", nameof(characterIds));
        var ids = new HashSet<string>(characterIds ?? []);
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        if (ids.Count < 2 || ids.Any(id => !rowsById.ContainsKey(id)))
            throw new ArgumentException(
                "A merge needs two or more distinct ids of current review characters; narrator and unknown-speaker roles are not review rows.",
                nameof(characterIds));

        CharacterReview[] members = ids
            .Select(id => rowsById[id])
            .OrderBy(AnalysisResult.IdentityRank)
            .ThenBy(row => row.CharacterId, StringComparer.Ordinal)
            .ToArray();
        CharacterReview survivor = members[0];
        var aliases = new List<string>();
        var originalIds = new List<string>();
        var spans = new List<SourceSpan>();
        // Original ids partition across members, so these per-id unions never collide.
        var pronouns = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        var overrides = new Dictionary<string, CastingPreference>();
        foreach (CharacterReview member in members)
        {
            originalIds.AddRange(member.OriginalIds);
            aliases.AddRange(member.Aliases);
            spans.AddRange(member.Spans);
            foreach (string originalId in member.OriginalIds)
            {
                if (member.PronounsByOriginalId.TryGetValue(originalId, out IReadOnlyDictionary<string, int>? counts))
                    pronouns[originalId] = counts;
                if (member.Overrides.TryGetValue(originalId, out CastingPreference preference))
                    overrides[originalId] = preference;
            }
        }
        var merged = new CharacterReview(
            survivor.CharacterId,
            survivor.DisplayName,
            members.Sum(member => member.PassageCount),
            DistinctInOrder(aliases),
            members.SelectMany(member => member.Samples).Take(MaxSamples).ToArray(),
            spans,
            DistinctInOrder(originalIds),
            pronouns,
            overrides);
        CurrentAnalysis = analysis.WithCharacters(
            analysis.Characters.Where(row => !ids.Contains(row.CharacterId)).Append(merged));
        return CurrentAnalysis;
    }

    /// <summary>
    /// Records or clears one review row's explicit casting preference. Both are whole-row
    /// decisions: setting replaces every per-original override the row carries with one
    /// row-wide value, and clearing removes every active override, including member overrides
    /// inherited through a merge, so the retained evidence speaks again. Raw evidence and the
    /// suggestion it implies are never rewritten. Refusals leave the review state untouched.
    /// </summary>
    public AnalysisResult SetCastingPreference(string characterId, CastingPreference? preference)
    {
        RequireConversionUnlocked("Changing a casting preference");
        lock (_castGate)
        {
            CharacterReview character = RequireCharacter(characterId);
            var overrides = new Dictionary<string, CastingPreference>();
            if (preference is not null)
                overrides[characterId] = preference.Value;
            CurrentAnalysis = CurrentAnalysis!.WithCharacters(
                CurrentAnalysis.Characters.Select(row =>
                    row.CharacterId == characterId ? character with { Overrides = overrides } : row));
            return CurrentAnalysis;
        }
    }

    /// <summary>
    /// Refreshes the voice catalog through the provider; the same Catalog operation every time.
    /// On an outage the last success stays current and is stale-marked; with no prior success the
    /// failure is reported without a catalog.
    /// </summary>
    public CatalogRefreshResult RefreshCatalog(CancellationToken cancellation)
    {
        RequireConversionUnlocked("Refreshing the voice catalog");
        return RefreshCatalogCore(cancellation);
    }

    /// <summary>
    /// The accent selection of the last automatic casting pass, which also governs the pools a
    /// later manual-takeover repair relocates from. Starts at the casting screen's US + UK filter.
    /// </summary>
    public AccentSelection CastingAccents { get; private set; } = new(Us: true, Uk: true, Other: false);

    /// <summary>Records the current accent selection; the conversion checkpoint freezes it.</summary>
    public void SetCastingAccents(AccentSelection accents)
    {
        RequireConversionUnlocked("Changing the accent selection");
        CastingAccents = accents;
    }

    /// <summary>
    /// The ordered cast roles: the narrator, the one unknown speaker, then the ranked characters
    /// of the live analysis with their dialogue-passage counts and current casting preference.
    /// </summary>
    public IReadOnlyList<CastRole> CastRoles
    {
        get
        {
            lock (_castGate)
                return CastRolesCore(CurrentAnalysis);
        }
    }

    /// <summary>
    /// One consistent read of the whole cast state: the ordered roles, each role's assignment and
    /// user-visible problem reason (the casting note first, then the readiness problem), the
    /// readiness gate with its problem list, and the standing automatic-casting count — all taken
    /// from one lock-protected read. Completing a book clears the cast on the conversion's
    /// background thread, so a screen that re-read the workflow per row could pair a role list
    /// with an assignment or readiness answer from a half-cleared book (a role that no longer
    /// exists). One snapshot can never disagree with itself, and its roles are the only roles it
    /// will ever be asked about.
    /// </summary>
    internal CastSnapshot ReadCastSnapshot()
    {
        lock (_castGate)
        {
            AnalysisResult? analysis = CurrentAnalysis;
            IReadOnlyList<CastRole> roles = CastRolesCore(analysis);
            CastReadiness readiness = ReadinessCore(roles, CurrentCatalog);
            var reasonByRole = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CastRoleProblem problem in readiness.Problems)
                reasonByRole[problem.Role.RoleKey] = problem.Reason;
            CastRoleState[] states = roles
                .Select(role => new CastRoleState(
                    role,
                    AssignmentOrNull(role),
                    _castingNotes.TryGetValue(role.RoleKey, out string? note)
                        ? note
                        : reasonByRole.TryGetValue(role.RoleKey, out string? reason) ? reason : null))
                .ToArray();
            return new CastSnapshot(
                roles,
                states,
                readiness,
                PendingAutoCastCountCore(analysis, roles),
                CurrentCatalog);
        }
    }

    /// <summary>The manual voice assignment held for the role, or null when the role is still empty.</summary>
    public CastAssignment? Assignment(CastRole role)
    {
        lock (_castGate)
        {
            RequireRole(role);
            return AssignmentOrNull(role);
        }
    }

    /// <summary>
    /// Whether the voice is a reserved voice of a role other than the given one. Only a
    /// user-chosen (manual) voice is reserved: automatic holdings never block a later manual
    /// decision, so a manual assignment may take over an automatic voice directly.
    /// </summary>
    public bool IsVoiceReserved(VoiceReference voice, CastRole forRole)
    {
        lock (_castGate)
            return IsVoiceReservedCore(voice, forRole, CastRolesCore(CurrentAnalysis));
    }

    /// <summary>
    /// Records the manual voice assignment for one role. A voice reserved by another role is
    /// refused without any state change, and a role that is not a current cast role is refused.
    /// A successful assignment takes over the voice from every automatic holder: exactly the
    /// affected automatic characters are relocated in the deterministic processing order by the
    /// same five-step precedence against the state as it now stands (the taken voice is reserved
    /// and no longer offered), or they are marked visibly unassigned with a reason when no
    /// eligible voice exists. The user's new choice and every unaffected assignment never move.
    /// </summary>
    public void AssignVoice(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Assigning a voice");
        lock (_castGate)
        {
            RequireRole(role);
            if (IsVoiceReservedCore(voice, role, CastRolesCore(CurrentAnalysis)))
                throw new ArgumentException(
                    $"The voice {voice.Provider}/{voice.VoiceId} is a reserved voice of another role.", nameof(voice));
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
            _castingNotes.Remove(role.RoleKey);
            RepairAutomaticHoldersOf(voice);
        }
    }

    /// <summary>
    /// The characters whose automatic casting would fill or refill them: every character role
    /// whose assignment is not manual. Zero without an analysis.
    /// </summary>
    public int PendingAutoCastCount
    {
        get
        {
            lock (_castGate)
            {
                AnalysisResult? analysis = CurrentAnalysis;
                return PendingAutoCastCountCore(analysis, CastRolesCore(analysis));
            }
        }
    }

    /// <summary>
    /// The per-role automatic-casting note: the block reason with its remedies while the role
    /// stands visibly unassigned or stranded, null otherwise. Cleared when the role gains any
    /// assignment. Ordinary reopening and rendering never changes it.
    /// </summary>
    public string? CastingNote(CastRole role)
    {
        lock (_castGate)
        {
            RequireRole(role);
            return _castingNotes.TryGetValue(role.RoleKey, out string? note) ? note : null;
        }
    }

    /// <summary>
    /// Runs one automatic casting pass over every character role without a manual assignment,
    /// with the current voice catalog and the given accent selection. Existing automatic
    /// choices are re-evaluated and seed the precedence's preservation step, so identical
    /// inputs yield identical outputs and repeating the pass never reshuffles. Deterministic,
    /// never synthesizes, never starts a conversion. Throws when no analysis has run.
    /// </summary>
    public AutoCastResult AutoCast(AccentSelection accents)
    {
        RequireConversionUnlocked("Running automatic casting");
        lock (_castGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            CastingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), CurrentCatalog, accents, seeds);
            return Apply(plan);
        }
    }

    /// <summary>
    /// Explicitly re-runs automatic casting under the current filter and pool: every automatic
    /// assignment is cleared first and re-planned with the previous choices seeding the
    /// preservation step, so among equally good candidates the previous automatic choice wins.
    /// Manual assignments are never moved. Throws when no analysis has run.
    /// </summary>
    public AutoCastResult RecastAutomatic(AccentSelection accents)
    {
        RequireConversionUnlocked("Re-running automatic casting");
        lock (_castGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            CastingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            foreach (string roleKey in seeds.Keys)
                _assignments.Remove(roleKey);
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), CurrentCatalog, accents, seeds);
            return Apply(plan);
        }
    }

    private AnalysisResult RequireAnalysisForCasting() =>
        CurrentAnalysis
        ?? throw new ArgumentException("Nothing to cast: analysis has not run for this conversion.", "accents");

    private Dictionary<string, CastAssignment> assignmentsSnapshot() =>
        new(_assignments, StringComparer.Ordinal);

    private Dictionary<string, VoiceReference> AutomaticChoices() => _assignments
        .Where(pair => pair.Value.Provenance == VoiceProvenance.Automatic)
        .ToDictionary(pair => pair.Key, pair => pair.Value.Voice, StringComparer.Ordinal);

    private IReadOnlyList<CastRole> CandidateRolesCore(AnalysisResult analysis)
    {
        var candidates = new List<CastRole>();
        foreach (CastRole role in CastRolesCore(analysis))
        {
            if (role.Kind != CastRoleKind.Character)
                continue;
            if (AssignmentOrNull(role) is { Provenance: VoiceProvenance.Manual })
                continue;
            candidates.Add(role);
        }
        return candidates;
    }

    /// <summary>Applies a plan: filled roles take their voice with automatic provenance (their
    /// note clears), blocked roles become visibly unassigned carrying the reason and remedies.
    /// Manual assignments are never touched — the plan's candidates exclude them.</summary>
    private AutoCastResult Apply(AutomaticCasting.CastingPlan plan)
    {
        foreach ((CastRole role, VoiceReference voice) in plan.Filled)
        {
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
            _castingNotes.Remove(role.RoleKey);
        }
        foreach (AutoCastBlock block in plan.Blocked)
        {
            // A blocked role reads visibly unassigned: only a manual assignment survives a
            // pass, and blocked candidates never hold one.
            _assignments.Remove(block.Role.RoleKey);
            _castingNotes[block.Role.RoleKey] = Note(block.Reason, block.Remedies);
        }
        return new AutoCastResult(
            plan.Filled.Count,
            plan.Blocked.Count,
            plan.Filled.Select(entry => entry.Role).ToArray(),
            plan.Blocked.ToArray());
    }

    private static string Note(string reason, IReadOnlyList<string> remedies) =>
        reason + " " + string.Join(" ", remedies);

    /// <summary>
    /// Relocates every automatic holder of the voice a manual assignment just took, in the
    /// deterministic processing order, by the same five-step precedence against the current
    /// assignments with the taken voice reserved. A holder with no eligible voice becomes
    /// visibly unassigned with its reason and remedies. Unaffected roles are never touched.
    /// </summary>
    private void RepairAutomaticHoldersOf(VoiceReference takenVoice)
    {
        if (CurrentAnalysis is not { } analysis)
            return;
        List<CastRole> affected = CandidateRolesCore(analysis)
            .Where(role => AssignmentOrNull(role) is { Provenance: VoiceProvenance.Automatic } assignment
                && assignment.Voice == takenVoice)
            .ToList();
        if (affected.Count == 0)
            return;

        Dictionary<string, VoiceReference> seeds = AutomaticChoices();
        Dictionary<string, CastAssignment> snapshot = assignmentsSnapshot();
        foreach (CastRole role in affected)
            snapshot.Remove(role.RoleKey);
        // The taken voice is now a manual reservation and leaves every pool on its own; the
        // stranded holders' held voice is gone, so nothing seeds their preservation step. The
        // accent selection of the last casting pass governs the repair pools, defaulting to
        // the screen's US + UK start before any pass ran.
        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            analysis, affected, snapshot, CurrentCatalog, CastingAccents, seeds);
        Apply(plan);
    }

    /// <summary>
    /// Forces an assignment past the reservation guard so readiness's independent conflict
    /// re-check stays observable; production callers always go through AssignVoice.
    /// </summary>
    internal void ForceAssignment(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Forcing an assignment");
        lock (_castGate)
        {
            RequireRole(role);
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
        }
    }

    /// <summary>
    /// The readiness gate over all roles: complete only when every role holds an assignment that
    /// is available in the current non-stale catalog and pairwise distinct. Problems name exactly
    /// the deficient roles, one each, in cast order; a conflict outranks an availability problem,
    /// because either way the role needs a new voice. Distinctness is re-checked here
    /// independently of the AssignVoice guard, so a stored duplicate can never read as ready.
    /// </summary>
    public CastReadiness Readiness
    {
        get
        {
            lock (_castGate)
                return ReadinessCore(CastRolesCore(CurrentAnalysis), CurrentCatalog);
        }
    }

    /// <summary>
    /// The readiness gate over an already-taken role list and catalog: complete only when every
    /// role holds an assignment that is available in the current non-stale catalog and pairwise
    /// distinct. Problems name exactly the deficient roles, one each, in cast order; a conflict
    /// outranks an availability problem, because either way the role needs a new voice.
    /// Distinctness is re-checked here independently of the AssignVoice guard, so a stored
    /// duplicate can never read as ready. Split out so the composite snapshot computes the same
    /// gate over the very role list it returns.
    /// </summary>
    private CastReadiness ReadinessCore(IReadOnlyList<CastRole> roles, EdgeCatalogResult? catalog)
    {
        bool availabilityVerified = catalog is { IsStale: false };
        var problemByRole = new Dictionary<string, CastRoleProblem>();
        var assigned = new List<(CastRole Role, VoiceReference Voice)>();
        foreach (CastRole role in roles)
        {
            CastAssignment? assignment = AssignmentOrNull(role);
            if (assignment is null)
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Unassigned, $"{role.DisplayName} has no voice chosen yet.");
            else
                assigned.Add((role, assignment.Voice));
        }

        foreach (IGrouping<VoiceReference, (CastRole Role, VoiceReference Voice)> duplicate
            in assigned.GroupBy(entry => entry.Voice).Where(group => group.Count() > 1))
        {
            foreach (CastRole role in duplicate.Select(entry => entry.Role))
            {
                string other = duplicate.First(entry => entry.Role.RoleKey != role.RoleKey).Role.DisplayName;
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Conflict,
                    $"{duplicate.Key.VoiceId} is also the reserved voice of {other}.");
            }
        }

        foreach ((CastRole role, VoiceReference voice) in assigned)
        {
            if (problemByRole.ContainsKey(role.RoleKey))
                continue;
            if (!availabilityVerified)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.AvailabilityUnverified,
                    $"{voice.VoiceId} could not be checked against a current voice catalog.");
                continue;
            }
            VoiceCatalogRecord? record = catalog!.Records
                .FirstOrDefault(candidate => candidate.Reference == voice);
            if (record is null)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    $"{voice.VoiceId} is no longer in the service catalog.");
            }
            else if (!record.Available)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    record.ProblemReason ?? $"{voice.VoiceId} is not usable.");
            }
        }

        CastRoleProblem[] problems = roles
            .SelectMany(role => problemByRole.TryGetValue(role.RoleKey, out CastRoleProblem? problem)
                ? [problem]
                : Array.Empty<CastRoleProblem>())
            .ToArray();
        return new CastReadiness(problems.Length == 0, problems);
    }

    private IReadOnlyList<CastRole> CastRolesCore(AnalysisResult? analysis)
    {
        var roles = new List<CastRole>
        {
            new(CastRoleKind.Narrator, null, "Narrator", 0, null),
            new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null),
        };
        if (analysis is not null)
        {
            roles.AddRange(analysis.Characters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference)));
        }
        else
        {
            roles.AddRange(_restoredCharacters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference)));
        }
        return roles;
    }

    private int PendingAutoCastCountCore(AnalysisResult? analysis, IReadOnlyList<CastRole> roles) =>
        analysis is null
            ? 0
            : roles.Count(role => role.Kind == CastRoleKind.Character
                && AssignmentOrNull(role) is not { Provenance: VoiceProvenance.Manual });

    private bool IsVoiceReservedCore(VoiceReference voice, CastRole forRole, IReadOnlyList<CastRole> roles)
    {
        RequireRole(forRole, roles);
        return roles.Any(other => other.RoleKey != forRole.RoleKey
            && AssignmentOrNull(other) is { Provenance: VoiceProvenance.Manual } manual
            && manual.Voice == voice);
    }

    private CastAssignment? AssignmentOrNull(CastRole role) =>
        _assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment : null;

    private CastRole RequireRole(CastRole role, IReadOnlyList<CastRole>? roles = null) =>
        (roles ?? CastRoles).SingleOrDefault(candidate => candidate.RoleKey == role.RoleKey)
        ?? throw new ArgumentException($"Not a current cast role: {role.DisplayName}.");

    private CharacterReview RequireCharacter(string characterId)
    {
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new ArgumentException("No review characters: analysis has not run for this conversion.", nameof(characterId));
        return analysis.Characters.SingleOrDefault(row => row.CharacterId == characterId)
            ?? throw new ArgumentException($"Not a current review character: {characterId}.");
    }

    private static string[] DistinctInOrder(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(value => seen.Add(value)).ToArray();
    }

    /// <summary>
    /// Everything one frozen conversion run needs: the checkpoint and identity it validates
    /// against, the retained work, and the already-committed state a resume starts from. The
    /// recovery phase and finalization state are the record's own, so a resume keeps a record that
    /// already reached finalization from moving backwards.
    /// </summary>
    private sealed record FrozenConversionRequest(
        ConversionSnapshot Snapshot,
        string WorkRoot,
        string SnapshotSha256,
        SynthesisIdentity FrozenIdentity,
        IReadOnlyList<SynthesisChunk> Chunks,
        IReadOnlyList<CommittedChunk> SeededChunks,
        IReadOnlyList<RecoveryChunk> SeededEntries,
        IReadOnlyList<RecoveryPart> SeededParts,
        IEdgeSpeechProvider? SynthesisProvider,
        int EffectiveConcurrency,
        bool ConcurrencyCapped,
        CancellationTokenSource RunCancellation,
        IProgress<ConversionProgress>? Progress,
        string? RecoveryPhase,
        RecoveryFinalization? Finalization);
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.</summary>
internal delegate AnalysisResult AnalyzeRun(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress);
