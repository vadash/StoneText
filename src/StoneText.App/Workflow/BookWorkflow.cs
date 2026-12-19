using Serilog;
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
/// edits replace the live analysis with a new ranked result and never re-import or re-run the
/// worker.
/// Import keeps no persisted progress: an interrupted import is a visible failure, and a new
/// attempt begins with a fresh conversion identity. A successful analysis writes its committed
/// review rows as a checkpoint inside the conversion work tree, which the next launch may restore
/// before casting.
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
    private readonly Func<ICalibreImporter> _createImporter;
    private readonly AnalyzeRun _analyzeRun;
    private readonly TtsProviderRegistry _providers;
    private readonly OutputPolicy _outputPolicy;
    private readonly int _requestedConcurrency;
    private readonly int _exportConcurrency;
    private readonly int _validationParallelism;
    private readonly Func<IOpusPartEncoder> _exportEncoderFactory;
    private readonly Func<ISampleDecoder>? _createSampleDecoder;
    private readonly Func<StoneText.App.Audio.IM4bPackager>? _createM4bPackager;
    private readonly Func<StoneText.App.Conversion.ISynthesisTranscriber?>? _createSynthesisTranscriber;
    private readonly Func<IReadOnlyCollection<string>, SynthesisIdentity> _identitySource;
    private readonly Func<string, PronunciationLexicon> _lexiconSource;
    private readonly Func<IReadOnlySet<VoiceReference>> _excludedVoices;
    private readonly Func<IReadOnlyList<RememberedVoice>> _rememberedVoices;
    private readonly Func<TimeSpan, CancellationToken, Task>? _retryDelay;
    private readonly Func<DateTimeOffset>? _clock;
    private readonly BookState _state;

    private static readonly IReadOnlySet<VoiceReference> NoExcludedVoices = new HashSet<VoiceReference>();

    private static readonly IReadOnlyList<RememberedVoice> NoRememberedVoices = Array.Empty<RememberedVoice>();

    private static readonly ILogger Log = Serilog.Log.ForContext<BookWorkflow>();

    /// <summary>
    /// The DATA root this workflow was built for: the parent of the conversion work trees, the
    /// finished books, and the derived preview cache. Read-only, so a caller that needs derived
    /// data outside the book (the preview cache) answers from the same root the workflow owns.
    /// </summary>
    public string DataRoot { get; }

    /// <summary>
    /// Builds a workflow from the dependencies the root composed once at startup: the DATA root,
    /// the conversion-id source, the analysis run, the provider set, the lazy Calibre importer,
    /// the export policy and its two concurrency budgets, the export encoder factory, and an optional synthesis identity source.
    /// The identity source runs after the providers exist because it captures their catalog
    /// revisions; the encoder factory is created lazily at export, so a missing FFmpeg pair is a
    /// visible export failure rather than a constructor failure. See
    /// <see cref="BookWorkflowDependencies"/> for the composition contract.
    /// </summary>
    internal BookWorkflow(BookWorkflowDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(dependencies.DataRoot);
        ArgumentNullException.ThrowIfNull(dependencies.NewConversionId);
        ArgumentNullException.ThrowIfNull(dependencies.Analyze);
        ArgumentNullException.ThrowIfNull(dependencies.Providers);
        ArgumentNullException.ThrowIfNull(dependencies.OutputPolicy);
        ArgumentNullException.ThrowIfNull(dependencies.CreateExportEncoder);
        ArgumentNullException.ThrowIfNull(dependencies.CreateImporter);
        DataRoot = dependencies.DataRoot;
        _workspace = new ConversionWorkspace(dependencies.DataRoot);
        _newConversionId = dependencies.NewConversionId;
        _createImporter = dependencies.CreateImporter;
        _analyzeRun = dependencies.Analyze;
        _providers = dependencies.Providers;
        _outputPolicy = dependencies.OutputPolicy;
        _requestedConcurrency = dependencies.RequestedConcurrency;
        _exportConcurrency = dependencies.ExportConcurrency;
        _validationParallelism = dependencies.ValidationParallelism;
        _exportEncoderFactory = dependencies.CreateExportEncoder;
        _createSampleDecoder = dependencies.CreateSampleDecoder;
        _createM4bPackager = dependencies.CreateM4bPackager;
        _createSynthesisTranscriber = dependencies.CreateSynthesisTranscriber;
        _identitySource = dependencies.IdentitySource
            ?? (participating => SynthesisIdentity.Capture(CatalogRevisions(), _providers, participating));
        _lexiconSource = dependencies.PronunciationLexiconSource
            ?? (bookStem => PronunciationLexicon.LoadForBook(DataRoot, bookStem));
        _excludedVoices = dependencies.ExcludedVoices ?? (() => NoExcludedVoices);
        _rememberedVoices = dependencies.RememberedVoices ?? (() => NoRememberedVoices);
        _retryDelay = dependencies.RetryDelay;
        _clock = dependencies.Clock;
        _state = new BookState(IdleStatus(), ReadCastCore);
        RefreshRecoveryOffers();
        // A recovered book resumes from its own snapshot and must still fail when a catalog read
        // fails, so the display cache and the analysis checkpoint are published only for an
        // ordinary launch.
        if (ReadSnapshot().Unfinished is null)
        {
            RestoreAnalysisCheckpoint();
            LoadCachedCatalog();
        }
    }

    /// <summary>
    /// Publishes the last completed catalog saved under the DATA root, before the first screen
    /// reads the book. The startup refresh still replaces it with fresh provider answers; this
    /// only keeps the picker from opening empty while that read runs, and it never fails startup.
    /// </summary>
    private void LoadCachedCatalog()
    {
        if (CatalogCache.Load(DataRoot) is not { } cached)
            return;
        _state.Update(facts =>
        {
            facts.Catalog = cached.Catalog;
            facts.CatalogRevisions.Clear();
            foreach ((string providerId, string revision) in cached.Revisions)
                facts.CatalogRevisions[providerId] = revision;
        });
    }

    private static ConversionStatus IdleStatus() => new(
        ConversionPhase.Idle,
        Stage: null,
        0,
        0,
        0,
        0,
        SynthesisGroupWidths.None,
        Failure: null,
        0,
        []);

    /// <summary>
    /// One consistent read of the whole live book, taken from the book state: the import, the
    /// analysis, the catalog, the cast with its readiness and accent selection, the conversion
    /// status, the checkpoint and in-flight flags, and the unfinished conversion offered on disk.
    /// Every screen takes one of these instead of re-reading the workflow per fact, so it can never
    /// pair an import with an analysis or a cast from a different state of the book. Completing a
    /// book clears all of it on a background thread, and this single read is what makes that clear
    /// observable as one step.
    /// </summary>
    internal BookSnapshot ReadSnapshot() => _state.Read();

    /// <summary>
    /// Sets one chapter's inclusion and returns the snapshot it published with the change. Its
    /// bulk partner <see cref="SetChaptersIncluded"/> sets every chapter, and both take the same
    /// gate: inclusion is a book mutation because a conversion plans its chunks from the included
    /// set, so the checkpoint's freeze covers each call. Two refusals take nothing and still return
    /// a snapshot: a frozen book, and a value that names no chapter of the live import, which is the
    /// case for a value from a book the state no longer holds. Neither throws: the row that wrote
    /// re-reads the live snapshot after the write and has no catch, so it shows the book's value,
    /// which is the truth either way.
    /// </summary>
    internal BookSnapshot SetChapterIncluded(ChapterInclusion chapter, bool included) =>
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.Import is not { } import)
                return;
            Chapter? live = import.Chapters.FirstOrDefault(candidate =>
                chapter.Names(import.ConversionId, candidate.SpinePosition));
            live?.SetIncluded(included);
        });

    /// <summary>
    /// Sets every chapter of the live import in one write through the same gate as
    /// <see cref="SetChapterIncluded"/>: a bulk action is one book mutation, so a reader never sees
    /// half the book moved, and the freeze refuses it exactly as it refuses one chapter.
    /// </summary>
    internal BookSnapshot SetChaptersIncluded(bool included) =>
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.Import is not { } import)
                return;
            foreach (Chapter chapter in import.Chapters)
                chapter.SetIncluded(included);
        });

    /// <summary>Starts the single-flight analysis run owned by the book state.</summary>
    internal BookState.RunScope BeginAnalysisRun() => _state.BeginAnalysisRun();

    /// <summary>
    /// Subscribes a close-drain callback for an active analysis run, atomically with the active
    /// check, and returns false when no run is active.
    /// </summary>
    internal bool TryBeginAnalysisDrain(Action onSettled) => _state.TryBeginAnalysisDrain(onSettled);

    /// <summary>
    /// Subscribes a close-drain callback for an active conversion run, atomically with the active
    /// check, and returns false when no run is active.
    /// </summary>
    internal bool TryBeginConversionDrain(Action onSettled) => _state.TryBeginConversionDrain(onSettled);

    /// <summary>Graceful-first cancellation of the running analysis; a no-op when idle.</summary>
    public void CancelAnalysis() => _state.CancelAnalysis();

    /// <summary>Raised on the run-settling thread once a started analysis has fully settled.</summary>
    public event Action? AnalysisSettled
    {
        add => _state.AnalysisSettled += value;
        remove => _state.AnalysisSettled -= value;
    }

    /// <summary>Raised on the settling thread once a started conversion has fully settled.</summary>
    public event Action? ConversionSettled
    {
        add => _state.ConversionSettled += value;
        remove => _state.ConversionSettled -= value;
    }

    /// <summary>
    /// Completes when no conversion is in flight: immediately when none is, otherwise on
    /// <see cref="ConversionSettled"/>. The settlement is subscribed before the in-flight flag is
    /// read a second time, so a conversion that settles between the first read and the
    /// subscription is still seen as settled; the subscription is dropped whatever happens.
    /// </summary>
    public async Task WaitForConversionIdleAsync(CancellationToken cancellation)
    {
        if (!ReadSnapshot().ConversionInFlight)
            return;
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSettled() => idle.TrySetResult();
        ConversionSettled += OnSettled;
        try
        {
            if (!ReadSnapshot().ConversionInFlight)
                return;
            await idle.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            ConversionSettled -= OnSettled;
        }
    }

    /// <summary>Graceful-first cancellation of the running conversion; a no-op when idle.</summary>
    public void CancelConversion() => _state.CancelConversion();
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.
/// <paramref name="workerStarted"/> receives the worker's process id once the child starts.</summary>
internal delegate AnalysisResult AnalyzeRun(
    AnalysisJob job,
    CancellationToken cancellation,
    IProgress<WorkerProtocol.AnalysisProgress>? progress,
    Action<int>? workerStarted);
