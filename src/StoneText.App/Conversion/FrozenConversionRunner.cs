using System.Threading.Channels;
using Serilog;
using StoneText.App.Audio;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The state an earlier attempt of this book already committed, which a resumed run starts from:
/// the committed chunks a resume reuses, the recovery entries and part records they left, and
/// whether this run synthesizes the remaining chunks at all. A snapshot every chunk of which was
/// already committed synthesizes nothing and only exports, finalizes, and cleans up.
/// </summary>
internal sealed record SeededConversion(
    IReadOnlyList<CommittedChunk> Chunks,
    IReadOnlyList<RecoveryChunk> Entries,
    IReadOnlyList<RecoveryPart> Parts,
    bool Synthesize);

/// <summary>
/// The point the recovery record already reached: its phase and its finalization state. Both are
/// the record's own, so a resumed run never reports an earlier phase and never loses a recorded
/// finalization; both are null for a fresh attempt.
/// </summary>
internal sealed record RecoveryContinuation(string? Phase, RecoveryFinalization? Finalization);

/// <summary>
/// Everything one frozen conversion run needs: the checkpoint and identity it validates against,
/// the retained work tree and the DATA-root paths the plan, export, finalization, and cleanup
/// write under, the already-committed state a resume starts from, the collaborators the run builds
/// its synthesis and export from, the run's linked cancellation, and the synchronous sink every
/// report goes to. The runner owns the plan, the recovery ledger, the lazy encoder, the commit
/// channel, and the failure precedence; the caller owns the book state and maps each report.
/// </summary>
internal sealed record FrozenConversionRequest(
    ConversionSnapshot Snapshot,
    ConversionWorkTree Tree,
    string SnapshotSha256,
    SynthesisIdentity FrozenIdentity,
    IReadOnlyList<SynthesisChunk> Chunks,
    SeededConversion Seeded,
    SynthesisGroupWidths Widths,
    CancellationTokenSource RunCancellation,
    FrozenConversionSink Report,
    TtsProviderRegistry Providers,
    Func<IReadOnlyCollection<string>, SynthesisIdentity> IdentitySource,
    Func<IOpusPartEncoder> CreateEncoder,
    Func<ISampleDecoder>? CreateSampleDecoder,
    string DataRoot,
    string BooksParent,
    string WorkParent,
    int ExportConcurrency,
    RecoveryContinuation Continuation);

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
    SynthesisGroupWidths? Widths = null,
    int? FallbackChunks = null,
    IReadOnlyList<string>? FallbackRoles = null,
    bool? SynthesisSettled = null,
    PlannedPart? CommittedPart = null,
    string? PopKeptChunk = null);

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
/// work tree. Every chunk, part, and cleaning step is reported through the request's sink; export
/// failures win over the cancellation they cause in synthesis, a cancelled run keeps its committed
/// work without finalizing, and a started cleanup always runs to its end. The plan, the recovery
/// ledger, the lazy encoder, and the commit channel are this runner's own.
/// </summary>
internal sealed class FrozenConversionRunner
{
    private static readonly ILogger Log = Serilog.Log.ForContext<FrozenConversionRunner>();

    private readonly FrozenConversionRequest _request;
    private readonly PartPlan _plan;
    private readonly ConversionRecoveryLedger _recovery;
    private readonly FallbackTally _tally;
    // The reservations the checkpoint froze: the voices a role switches to once its online voice
    // failed twice, so a resume never re-derives them from the cast.
    private readonly IReadOnlyDictionary<string, VoiceReference> _reserved;
    private bool _synthesisSettled;
    // The commit gate serializes its callback, so the running count needs no more than a field.
    private int _committedChunks;

    public FrozenConversionRunner(FrozenConversionRequest request)
    {
        _request = request;
        // The plan measures the real spawn command line, so it needs the DATA root the export's
        // work tree and book folder live under; tree.Root is DataRoot/work/<conversion id>.
        _plan = ChapterPartPlanner.Plan(request.Snapshot, request.DataRoot);
        _reserved = request.Snapshot.Assignments
            .Where(assignment => assignment.Fallback is not null)
            .ToDictionary(
                assignment => assignment.Role,
                assignment => assignment.Fallback!,
                StringComparer.Ordinal);
        // Seeded chunks were committed by an earlier attempt of this book, so a resumed run that
        // synthesizes nothing still reports the fallback chunks it inherited.
        _tally = new FallbackTally(_reserved);
        foreach (CommittedChunk seeded in request.Seeded.Chunks)
            _tally.Note(seeded);
        _recovery = new ConversionRecoveryLedger(
            request.Tree.Recovery,
            request.Snapshot.ConversionId,
            request.SnapshotSha256,
            request.Seeded.Entries,
            request.Seeded.Parts,
            request.Continuation.Phase,
            request.Continuation.Finalization);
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
        _synthesisSettled = !_request.Seeded.Synthesize;
        Report(new FrozenConversionUpdate(
            TotalParts: _plan.TotalParts,
            CompletedParts: 0,
            FallbackChunks: _tally.Chunks,
            FallbackRoles: _tally.Roles,
            SynthesisSettled: _synthesisSettled));

        IOpusPartEncoder encoder;
        try
        {
            encoder = _request.CreateEncoder();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ConversionFailedException(ConversionStage.Export, ex.Message);
        }

        using (encoder)
        {
            var export = new ConversionExportRun(
                _request.Snapshot,
                _plan,
                _request.Tree,
                _request.BooksParent,
                encoder,
                _request.ExportConcurrency,
                _recovery,
                _request.RunCancellation,
                (completed, part) => OnPartsCommitted(completed, part));

            ChannelWriter<CommittedChunk>? commits = null;
            IAsyncEnumerable<CommittedChunk> delivered = AsyncEnumerable.Empty<CommittedChunk>();
            ConversionRun? run = null;
            if (_request.Seeded.Synthesize)
            {
                // Synthesis commits ahead of export readiness, so the stream is unbounded to keep
                // the batches off a slow export, and the export pump is its only reader.
                Channel<CommittedChunk> channel = Channel.CreateUnbounded<CommittedChunk>(
                    new UnboundedChannelOptions { SingleReader = true });
                commits = channel.Writer;
                delivered = channel.Reader.ReadAllAsync();
                Dictionary<string, VoiceReference> voices = _request.Snapshot.Assignments.ToDictionary(
                    assignment => assignment.Role,
                    assignment => new VoiceReference(assignment.Provider, assignment.VoiceId),
                    StringComparer.Ordinal);
                // The same reservations the tally counts against, so a chunk can only be counted as
                // fallback for the role whose reservation actually voiced it.
                var fallbacks = new FallbackPlan(_reserved);
                run = new ConversionRun(
                    _request.Providers,
                    _request.Chunks,
                    voices,
                    fallbacks,
                    _request.Tree,
                    _recovery,
                    _request.FrozenIdentity,
                    _request.IdentitySource,
                    _request.RunCancellation,
                    committed => OnChunkCommitted(committed, channel.Writer),
                    sampleDecoder: CreateSampleDecoder(),
                    popKept: OnChunkPopKept);
            }

            if (run is null)
            {
                Report(new FrozenConversionUpdate(
                    Phase: ConversionPhase.Exporting,
                    Stage: ConversionStage.Export,
                    CompletedChunks: _request.Chunks.Count,
                    TotalChunks: _request.Chunks.Count,
                    CompletedParts: export.CompletedParts,
                    TotalParts: _plan.TotalParts));
            }

            Task? synthesis = run?.RunAsync();
            _recovery.BeginExport();
            Task exportTask = export.RunAsync(new CommittedChunkFeed(_request.Seeded.Chunks, delivered));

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
            _request.RunCancellation.Token.ThrowIfCancellationRequested();
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Finalizing,
                Stage: ConversionStage.Finalize,
                CompletedChunks: _request.Chunks.Count,
                TotalChunks: _request.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));
            ConversionFinalization.Run(_request.Snapshot, _plan, _request.BooksParent, _recovery);
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Finalized,
                Stage: ConversionStage.Finalize,
                CompletedChunks: _request.Chunks.Count,
                TotalChunks: _request.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));

            // Cleanup is not cancellable: the run's token was honoured before finalization, and a
            // delete that stopped midway would only leave residue. Started deletion runs to its
            // end, so the book either completes or names exactly why it could not.
            Report(new FrozenConversionUpdate(
                Phase: ConversionPhase.Cleaning,
                Stage: ConversionStage.Cleanup,
                CompletedChunks: _request.Chunks.Count,
                TotalChunks: _request.Chunks.Count,
                CompletedParts: export.CompletedParts,
                TotalParts: _plan.TotalParts));
            try
            {
                ConversionCleanup.Run(_request.Tree, _request.WorkParent);
            }
            catch (ConversionCleanupException ex)
            {
                ConversionCleanup.RecordFailure(_request.Tree, ex.Message);
                throw new ConversionFailedException(ConversionStage.Cleanup, ex.Message);
            }

            return new FrozenConversionOutcome(
                _request.Chunks.Count,
                _request.Chunks.Count,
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
            Widths: _request.Widths,
            CompletedChunks: _request.Seeded.Entries.Count + ++_committedChunks,
            TotalChunks: _request.Chunks.Count,
            FallbackChunks: _tally.Chunks,
            FallbackRoles: _tally.Roles));
        commits.TryWrite(committed);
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
    /// Records one chunk whose first attempt was kept because a native pop came back after the one
    /// regeneration. It never stops the run: the audio is committed and the export proceeds.
    /// </summary>
    private void OnChunkPopKept(string chunkId) =>
        Report(new FrozenConversionUpdate(PopKeptChunk: chunkId));

    /// <summary>
    /// The decoder the commit gate's pop check scans with, or null when the composition bound none
    /// or the bundled tools are missing. A missing pair warns and leaves the check unbound: the
    /// export already names that failure, and a synthesis run must not stop over a diagnostic.
    /// </summary>
    private ISampleDecoder? CreateSampleDecoder()
    {
        if (_request.CreateSampleDecoder is not { } create)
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

    private void Report(FrozenConversionUpdate update) => _request.Report(update);

    /// <summary>
    /// Counts the chunks a role's reserved fallback voice voiced, per role, for the run's status.
    /// A chunk counts by the voice its commit recorded, so a seeded chunk of a resumed run counts
    /// exactly like a fresh one, and a chunk voiced by the role's assigned voice never counts.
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
