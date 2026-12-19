using System.Threading.Channels;
using Serilog;
using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The valid committed work a resumed attempt starts from: the committed chunks a resume reuses,
/// the recovery entries and part records they left, whether this run synthesizes the remaining
/// chunks at all, and the point the recovery record already reached. A snapshot every chunk of
/// which was already committed synthesizes nothing and only exports, finalizes, and cleans up. A
/// fresh attempt uses <see cref="Empty"/>: nothing committed, every chunk to synthesize. The phase
/// and finalization are the record's own, so a resumed run never reports an earlier phase and
/// never loses a recorded finalization.
/// </summary>
internal sealed record ResumeBaseline(
    IReadOnlyList<CommittedChunk> Chunks,
    IReadOnlyList<RecoveryChunk> Entries,
    IReadOnlyList<RecoveryPart> Parts,
    bool Synthesize,
    string? Phase,
    RecoveryFinalization? Finalization)
{
    /// <summary>A fresh start: nothing committed, every chunk still to synthesize.</summary>
    public static ResumeBaseline Empty { get; } =
        new([], [], [], Synthesize: true, Phase: null, Finalization: null);

    /// <summary>
    /// Derives the baseline once a recovery validated: the committed work is the validation's
    /// accepted entries and chunks, the parts and continuation are the record's own, and the
    /// chunks the validation did not accept are what a resume still synthesizes. The same split
    /// is returned, so a caller that needs the missing work never repeats the membership check.
    /// </summary>
    public static (ResumeBaseline Baseline, IReadOnlyList<SynthesisChunk> Remaining) Derive(
        RecoveryValidation validation,
        RecoveryDocument recovery,
        IReadOnlyList<SynthesisChunk> chunks)
    {
        HashSet<int> committed = [.. validation.Entries.Select(entry => entry.ChunkIndex)];
        SynthesisChunk[] remaining = [.. chunks.Where(chunk => !committed.Contains(chunk.Index))];
        return (
            new ResumeBaseline(
                validation.Committed,
                validation.Entries,
                recovery.Parts ?? [],
                remaining.Length > 0,
                recovery.Phase,
                recovery.Finalization),
            remaining);
    }
}

/// <summary>
/// The frozen facts one conversion attempt runs against: the checkpoint and identity it validates
/// against, the chunk stream, the retained work tree, and the resume baseline it starts from. The
/// preparation builds it before any fallible work; the runner derives the plan, the reservations,
/// the fallback tally, and the recovery ledger from it.
/// </summary>
internal sealed record FrozenAttempt(
    ConversionSnapshot Snapshot,
    string SnapshotSha256,
    SynthesisIdentity Identity,
    IReadOnlyList<SynthesisChunk> Chunks,
    ConversionWorkTree Tree,
    ResumeBaseline Baseline,
    PronunciationLexicon? Lexicon = null);

/// <summary>
/// The collaborators and paths one frozen conversion run executes with: the provider registry and
/// identity source synthesis builds from, the encoder and sample decoder factories, the DATA-root
/// and workspace paths the plan, export, finalization, and cleanup write under, the export
/// concurrency, the run's linked cancellation, and the synchronous sink every report goes to. The
/// driver composes it and owns the linked cancellation; the runner owns the plan, the recovery
/// ledger, the lazy encoder, the commit channel, and the failure precedence, while the caller owns
/// the book state and maps each report.
/// </summary>
internal sealed record FrozenRunContext(
    TtsProviderRegistry Providers,
    Func<IReadOnlyCollection<string>, SynthesisIdentity> IdentitySource,
    Func<IOpusPartEncoder> CreateEncoder,
    Func<ISampleDecoder>? CreateSampleDecoder,
    string DataRoot,
    string BooksParent,
    string WorkParent,
    int ExportConcurrency,
    int ValidationParallelism,
    CancellationTokenSource RunCancellation,
    FrozenConversionSink Report,
    Func<TimeSpan, CancellationToken, Task>? RetryDelay = null,
    Func<DateTimeOffset>? Clock = null,
    Func<ISynthesisTranscriber?>? CreateSynthesisTranscriber = null,
    Func<IM4bPackager>? CreateM4bPackager = null);

/// <summary>
/// One report of a frozen conversion run. Every member is a fact this one report settles; a null
/// member leaves the caller's value alone, so a report that only advances a counter never rewrites
/// the phase beside it. A phase report is the one the screen shows as progress, and it clears the
/// standing failure line because the run advanced past it. <c>CommittedPart</c> names the part this
/// report exported — a resumed run's reused part arrives null and is never claimed as new work.
/// </summary>
internal sealed record FrozenConversionUpdate(
    ConversionPhase? Phase = null,
    ConversionStage? Stage = null,
    int? CompletedChunks = null,
    int? TotalChunks = null,
    int? CompletedParts = null,
    int? TotalParts = null,
    int? FallbackChunks = null,
    IReadOnlyList<string>? FallbackRoles = null,
    bool? SynthesisSettled = null,
    PlannedPart? CommittedPart = null,
    string? PopKeptChunk = null,
    FallbackChange? FallbackChange = null,
    string? AuditKeptChunk = null);

/// <summary>The final counts of one finished frozen conversion run, reported once it returns.</summary>
internal sealed record FrozenConversionOutcome(
    int CompletedChunks, int TotalChunks, int CompletedParts, int TotalParts);

/// <summary>
/// Receives every report of a frozen conversion run synchronously on the reporting thread, so the
/// caller's state write and the report it belongs to are one step.
/// </summary>
internal delegate void FrozenConversionSink(FrozenConversionUpdate update);

/// <summary>
/// One frozen conversion through its full lifecycle: optional bounded synthesis, the overlapping
/// chapter export, the metadata finalization, and finally the removal of the conversion's owned
/// work tree. Every chunk, part, and cleaning step is reported through the run context's sink; export
/// failures win over the cancellation they cause in synthesis, a cancelled run keeps its committed
/// work without finalizing, and a started cleanup always runs to its end. The plan, the recovery
/// ledger, the lazy encoder, and the commit channel are this runner's own.
/// </summary>
internal sealed class FrozenConversionRunner
{
    private static readonly ILogger Log = Serilog.Log.ForContext<FrozenConversionRunner>();

    private readonly FrozenAttempt _attempt;
    private readonly FrozenRunContext _context;
    private readonly PartPlan _plan;
    private readonly ConversionRecoveryLedger _recovery;
    private readonly FallbackTally _tally;
    // The reservations the checkpoint froze: the voices a role switches to once its online voice
    // failed twice, so a resume never re-derives them from the cast.
    private readonly IReadOnlyDictionary<string, VoiceReference> _reserved;
    private bool _synthesisSettled;
    // Fresh commits held back from the export pump while the post-synthesis audit runs, so a
    // chapter is never exported from a take the audit is about to replace.
    private List<CommittedChunk>? _bufferedFresh;
    // The commit gate serializes its callback, so the running count needs no more than a field.
    private int _committedChunks;

    public FrozenConversionRunner(FrozenAttempt attempt, FrozenRunContext context, PartPlan? plan = null)
    {
        _attempt = attempt;
        _context = context;
        // The plan measures the real spawn command line, so it needs the DATA root the export's
        // work tree and book folder live under; tree.Root is DataRoot/work/<conversion id>. A
        // caller that already planned the attempt passes it so one attempt plans once.
        _plan = plan ?? ChapterPartPlanner.Plan(attempt.Snapshot, context.DataRoot);
        _reserved = attempt.Snapshot.Assignments
            .Where(assignment => assignment.Fallback is not null)
            .ToDictionary(
                assignment => assignment.Role,
                assignment => assignment.Fallback!,
                StringComparer.Ordinal);
        // Baseline chunks were committed by an earlier attempt of this book, so a resumed run that
        // synthesizes nothing still reports the fallback chunks it inherited.
        _tally = new FallbackTally(_reserved);
        foreach (CommittedChunk committed in attempt.Baseline.Chunks)
            _tally.Note(committed);
        _recovery = new ConversionRecoveryLedger(
            attempt.Tree.Recovery,
            attempt.Snapshot.ConversionId,
            attempt.SnapshotSha256,
            attempt.Baseline.Entries,
            attempt.Baseline.Parts,
            attempt.Baseline.Phase,
            attempt.Baseline.Finalization);
    }

    /// <summary>
    /// Drives the frozen conversion to its end and returns its final counts. A failure is the same
    /// typed <see cref="ConversionFailedException"/> the workflow settles, and a cancellation keeps
    /// every committed chunk and part without finalizing or cleaning up.
    /// </summary>
    public async Task<FrozenConversionOutcome> RunAsync()
    {
        // The first report settles the plan's part total and the fallback chunks this run
        // inherited; a run that synthesizes nothing is already settled.
        _synthesisSettled = !_attempt.Baseline.Synthesize;
        Report(new FrozenConversionUpdate(
            TotalParts: _plan.TotalParts,
            CompletedParts: 0,
            FallbackChunks: _tally.Chunks,
            FallbackRoles: _tally.Roles,
            SynthesisSettled: _synthesisSettled));

        IOpusPartEncoder encoder;
        try
        {
            encoder = _context.CreateEncoder();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ConversionFailedException(ConversionStage.Export, ex.Message);
        }

        using (encoder)
        {
            var export = new ConversionExportRun(
                _attempt.Snapshot,
                _plan,
                _attempt.Tree,
                _context.BooksParent,
                encoder,
                _context.ExportConcurrency,
                _recovery,
                _context.RunCancellation,
                _context.ValidationParallelism,
                (completed, part) => OnPartsCommitted(completed, part));

            ChannelWriter<CommittedChunk>? commits = null;
            IAsyncEnumerable<CommittedChunk> delivered = AsyncEnumerable.Empty<CommittedChunk>();
            ConversionRun? run = null;
            if (_attempt.Baseline.Synthesize)
            {
                // Synthesis commits ahead of export readiness, so the stream is unbounded to keep
                // the batches off a slow export, and the export pump is its only reader.
                Channel<CommittedChunk> channel = Channel.CreateUnbounded<CommittedChunk>(
                    new UnboundedChannelOptions { SingleReader = true });
                commits = channel.Writer;
                delivered = channel.Reader.ReadAllAsync();
                Dictionary<string, VoiceReference> voices = _attempt.Snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => new VoiceReference(assignment.Provider, assignment.VoiceId),
                    StringComparer.Ordinal);
                Dictionary<string, double?> speeds = _attempt.Snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => assignment.Speed,
                    StringComparer.Ordinal);
                // The same reservations the tally counts against, so a chunk can only be counted as
                // fallback for the role whose reservation actually voiced it.
                var fallbacks = new FallbackPlan(_reserved, _context.Clock);
                run = new ConversionRun(
                    _context.Providers,
                    _attempt.Chunks,
                    _attempt.Baseline.Chunks,
                    voices,
                    fallbacks,
                    _attempt.Tree,
                    _recovery,
                    _attempt.Identity,
                    _context.IdentitySource,
                    _context.RunCancellation,
                    committed => OnChunkCommitted(committed, channel.Writer),
                    sampleDecoder: CreateSampleDecoder(),
                    popKept: OnChunkPopKept,
                    lexicon: _attempt.Lexicon ?? PronunciationLexicon.Empty,
                    retryDelay: _context.RetryDelay,
                    fallbackChanged: OnFallbackChanged,
                    createTranscriber: _context.CreateSynthesisTranscriber,
                    verifySynthesis: VerifyMode(),
                    speeds: speeds);
                if (_context.CreateSynthesisTranscriber is not null
                    && VerifyMode() != VerifySynthesisMode.Off)
                {
                    _bufferedFresh = [];
                }
            }

            if (run is null)
            {
                Report(new FrozenConversionUpdate(
                    Phase: ConversionPhase.Exporting,
                    Stage: ConversionStage.Export,
                    CompletedChunks: _attempt.Chunks.Count,
                    TotalChunks: _attempt.Chunks.Count,
                    CompletedParts: export.CompletedParts,
                    TotalParts: _plan.TotalParts));
            }

            Task? synthesis = run?.RunAsync();
            _recovery.BeginExport();
            Task exportTask = export.RunAsync(new CommittedChunkFeed(_attempt.Baseline.Chunks, delivered));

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
                if (synthesisError is null && _bufferedFresh is { } fresh)
                {
                    try
                    {
                        IReadOnlyList<CommittedChunk> audited = await run!
                            .AuditFreshChunksAsync(fresh, OnAuditKeptChunk)
                            .ConfigureAwait(false);
                        foreach (CommittedChunk committed in audited)
                            commits?.TryWrite(committed);
                        _recovery.Write();
                    }
                    catch (Exception ex)
                    {
                        synthesisError = ex;
                    }
                }
                try
                {
                    _synthesisSettled = true;
                    if (synthesisError is null)
                    {
                        // The chunk and part counts are already in the status: every commit wrote
                        // its own, so this report only settles the stream and names the export.
                        Report(new FrozenConversionUpdate(
                            Phase: ConversionPhase.Exporting,
                            Stage: ConversionStage.Export,
                            SynthesisSettled: true));
                    }
                    else
                    {
                        Report(new FrozenConversionUpdate(SynthesisSettled: true));
                    }
                }
                finally
                {
                    commits?.TryComplete();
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

            // A cancelled run keeps its committed work and never finalizes a book the user stopped.
            _context.RunCancellation.Token.ThrowIfCancellationRequested();
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Finalizing,
                Stage: ConversionStage.Finalize,
                CompletedChunks: _attempt.Chunks.Count,
                TotalChunks: _attempt.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));
            using IM4bPackager? m4bPackager = _attempt.Snapshot.OutputPolicy.IsM4bAac
                ? _context.CreateM4bPackager?.Invoke()
                : null;
            ConversionFinalization.Run(
                _attempt.Snapshot, _plan, _context.BooksParent, _recovery, _context.ValidationParallelism,
                m4bPackager, _attempt.Tree);
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Finalized,
                Stage: ConversionStage.Finalize,
                CompletedChunks: _attempt.Chunks.Count,
                TotalChunks: _attempt.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));

            // Cleanup is not cancellable: the run's token was honoured before finalization, and a
            // delete that stopped midway would only leave residue. Started deletion runs to its
            // end, so the book either completes or names exactly why it could not.
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Cleaning,
                Stage: ConversionStage.Cleanup,
                CompletedChunks: _attempt.Chunks.Count,
                TotalChunks: _attempt.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));
            try
            {
                ConversionCleanup.Run(_attempt.Tree, _context.WorkParent);
            }
            catch (ConversionCleanupException ex)
            {
                ConversionCleanup.RecordFailure(_attempt.Tree, ex.Message);
                throw new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            }

            return new FrozenConversionOutcome(
                _attempt.Chunks.Count,
                _attempt.Chunks.Count,
                export.CompletedParts,
                _plan.TotalParts);
        }
    }

    /// <summary>
    /// Counts one committed chunk and forwards it to the export pump. The reported count includes
    /// the chunks an earlier attempt committed, so it names the position in the whole snapshot.
    /// </summary>
    private void OnChunkCommitted(CommittedChunk committed, ChannelWriter<CommittedChunk> commits)
    {
        _tally.Note(committed);
        Report(new FrozenConversionUpdate(
            Phase: ConversionPhase.Synthesizing,
            Stage: ConversionStage.Synthesis,
            CompletedChunks: _attempt.Baseline.Entries.Count + ++_committedChunks,
            TotalChunks: _attempt.Chunks.Count,
            FallbackChunks: _tally.Chunks,
            FallbackRoles: _tally.Roles));
        if (_bufferedFresh is { } buffered)
            buffered.Add(committed);
        else
            commits.TryWrite(committed);
    }

    /// <summary>The verification mode the frozen checkpoint carries; a checkpoint written before
    /// the audit existed reads as flagged.</summary>
    private VerifySynthesisMode VerifyMode() =>
        VerifySynthesisModeNames.TryParse(
            _attempt.Snapshot.OutputPolicy.VerifySynthesis, out VerifySynthesisMode mode)
            ? mode
            : VerifySynthesisMode.Flagged;

    /// <summary>
    /// Reports one chunk whose every audited take failed verification and whose lowest-WER take
    /// was kept. The label names its chapter and chunk so the Activity warning can do the same.
    /// </summary>
    private void OnAuditKeptChunk(SynthesisChunk chunk)
    {
        int ordinal = _plan.Chapters.FirstOrDefault(chapter => chapter.SpineIndex == chunk.SpineIndex)
            ?.ChapterOrdinal ?? chunk.SpineIndex + 1;
        Report(new FrozenConversionUpdate(
            AuditKeptChunk: $"Chapter {ordinal} chunk {chunk.ChunkId}"));
    }

    /// <summary>
    /// Reports the parts the export has committed. A run still synthesizing reports the synthesis
    /// phase, and one whose synthesis settled reports export, because that is the stage the screen
    /// must name beside the new part count.
    /// </summary>
    private void OnPartsCommitted(int completed, PlannedPart? part) =>
        Report(new FrozenConversionUpdate(
            Phase: _synthesisSettled ? ConversionPhase.Exporting : ConversionPhase.Synthesizing,
            Stage: _synthesisSettled ? ConversionStage.Export : ConversionStage.Synthesis,
            CompletedParts: completed,
            TotalParts: _plan.TotalParts,
            CommittedPart: part));

    /// <summary>
    /// Records one chunk whose best of three attempts was kept because every attempt still
    /// carried a pop or a quality defect. It never stops the run: the audio is committed and
    /// the export proceeds.
    /// </summary>
    private void OnChunkPopKept(string chunkId) =>
        Report(new FrozenConversionUpdate(PopKeptChunk: chunkId));

    /// <summary>
    /// Forwards one role's fallback switch or recovery to the caller as its own report, so the
    /// status and the Activity dock name the transition when it happens.
    /// </summary>
    private void OnFallbackChanged(FallbackChange change) =>
        Report(new FrozenConversionUpdate(FallbackChange: change));

    /// <summary>
    /// The decoder the commit gate's pop check scans with, or null when the composition bound none
    /// or the bundled tools are missing. A missing pair warns and leaves the check unbound: the
    /// export already names that failure, and a synthesis run must not stop over a diagnostic.
    /// </summary>
    private ISampleDecoder? CreateSampleDecoder()
    {
        if (_context.CreateSampleDecoder is not { } create)
            return null;
        try
        {
            return create();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "The native pop check is unavailable for this conversion.");
            return null;
        }
    }

    private void Report(FrozenConversionUpdate update) => _context.Report(update);

    /// <summary>
    /// Counts the chunks a role's reserved fallback voice voiced, per role, for the run's status.
    /// A chunk counts by the voice its commit recorded, so a committed chunk of a resumed run
    /// counts exactly like a fresh one, and a chunk voiced by the role's assigned voice never
    /// counts.
    /// </summary>
    private sealed class FallbackTally(IReadOnlyDictionary<string, VoiceReference> reserved)
    {
        private readonly Dictionary<string, int> _chunks = new(StringComparer.Ordinal);

        public int Chunks => _chunks.Values.Sum();

        /// <summary>The role keys with at least one fallback chunk, sorted ordinal for a stable line.</summary>
        public IReadOnlyList<string> Roles => [.. _chunks.Keys.OrderBy(role => role, StringComparer.Ordinal)];

        public void Note(CommittedChunk committed)
        {
            if (committed.Voice is not { } voice
                || !reserved.TryGetValue(committed.Chunk.Role, out VoiceReference? fallback)
                || fallback != voice)
                return;
            _chunks[committed.Chunk.Role] = _chunks.GetValueOrDefault(committed.Chunk.Role) + 1;
        }
    }
}
