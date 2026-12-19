using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>One committed chunk: the planned text, the committed audio, and the facts the
/// recovery record carries for it, including the measured speech loudness used for pre-concat
/// leveling.</summary>
internal sealed record CommittedChunk(
    SynthesisChunk Chunk,
    string RelativeNativePath,
    string ContentSha256,
    double DurationSeconds,
    VoiceReference? Voice = null,
    double? ActiveRmsDbfs = null,
    double? PeakDbfs = null,
    double? ActiveDurationSeconds = null,
    double? SpeakingRateCharsPerSecond = null,
    bool QualityRetried = false,
    int LastAttemptIndex = 0);

/// <summary>
/// The bounded synthesis run over the frozen checkpoint. Each participating provider's chunks
/// drain as one batch, in the dispatch group its provider declares: the online, CPU, and GPU
/// groups advance at the same time, while inside a group one provider runs at a time, at that
/// provider's own request width. A chunk commits only when its audio passes the native profile
/// check. A failure or cancellation stops dispatch, signals running requests through their real
/// cancellation token, keeps every committed chunk, and records the outcome in recovery.json.
/// </summary>
internal sealed partial class ConversionRun
{
    private readonly TtsProviderRegistry _providers;
    private readonly IReadOnlyList<SynthesisChunk> _chunks;
    private readonly IReadOnlyDictionary<string, VoiceReference> _voices;
    private readonly FallbackPlan _fallbacks;
    private readonly ConversionWorkTree _tree;
    private readonly ConversionRecoveryLedger _recovery;
    private readonly SynthesisIdentity _identity;
    private readonly Func<IReadOnlyCollection<string>, SynthesisIdentity> _currentIdentity;
    private readonly IReadOnlyCollection<string> _providerIds;
    private readonly IReadOnlyList<SynthesisBatch> _batches;
    private readonly CancellationTokenSource _cancellation;
    private readonly Action<CommittedChunk>? _committed;
    private readonly ISampleDecoder? _sampleDecoder;
    private readonly Action<string>? _popKept;
    private readonly Func<TimeSpan, CancellationToken, Task> _retryDelay;
    private readonly Action<FallbackChange>? _fallbackChanged;
    private readonly PronunciationLexicon _lexicon;
    private readonly Func<ISynthesisTranscriber?>? _createTranscriber;
    private readonly VerifySynthesisMode _verifySynthesis;
    private readonly IReadOnlyDictionary<string, double?>? _speeds;

    private readonly object _commitLock = new();
    private readonly object _committedCallbackLock = new();
    private readonly Dictionary<int, CommittedChunk> _committedChunks = [];
    private readonly HashSet<int> _alreadyCommitted = [];
    private ConversionFailedException? _failure;
    private int _stop;

    public ConversionRun(
        TtsProviderRegistry providers,
        IReadOnlyList<SynthesisChunk> chunks,
        IReadOnlyList<CommittedChunk> alreadyCommitted,
        IReadOnlyDictionary<string, VoiceReference> voices,
        FallbackPlan fallbacks,
        ConversionWorkTree tree,
        ConversionRecoveryLedger recovery,
        SynthesisIdentity identity,
        Func<IReadOnlyCollection<string>, SynthesisIdentity> currentIdentity,
        CancellationTokenSource cancellation,
        Action<CommittedChunk>? committed = null,
        ISampleDecoder? sampleDecoder = null,
        Action<string>? popKept = null,
        PronunciationLexicon? lexicon = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Action<FallbackChange>? fallbackChanged = null,
        Func<ISynthesisTranscriber?>? createTranscriber = null,
        VerifySynthesisMode verifySynthesis = VerifySynthesisMode.Off,
        IReadOnlyDictionary<string, double?>? speeds = null)
    {
        _providers = providers;
        _chunks = chunks;
        _voices = voices;
        _fallbacks = fallbacks;
        _tree = tree;
        _recovery = recovery;
        _identity = identity;
        _currentIdentity = currentIdentity;
        _providerIds = [.. identity.Providers.Select(section => section.ProviderId)];
        _cancellation = cancellation;
        _committed = committed;
        _sampleDecoder = sampleDecoder;
        _popKept = popKept;
        _retryDelay = retryDelay ?? (static (delay, token) => Task.Delay(delay, token));
        _fallbackChanged = fallbackChanged;
        _lexicon = lexicon ?? PronunciationLexicon.Empty;
        _createTranscriber = createTranscriber;
        _verifySynthesis = verifySynthesis;
        _speeds = speeds;
        // The validation materialized these chunks, so every one already matches its snapshot
        // chunk. A committed index is never dispatched again, and the returned and reported
        // commit counts include it, so the run covers the whole snapshot even though it only
        // synthesizes the missing chunks.
        foreach (CommittedChunk committedChunk in alreadyCommitted)
        {
            _alreadyCommitted.Add(committedChunk.Chunk.Index);
            _committedChunks[committedChunk.Chunk.Index] = committedChunk;
        }
        _batches = BuildBatches();
    }

    /// <summary>
    /// One provider's batch: the chunks it still synthesizes, ascending by chunk index, the width
    /// it runs at, and the dispatch group it belongs to.
    /// </summary>
    private sealed record SynthesisBatch(
        string ProviderId,
        SynthesisGroup Group,
        int Width,
        IReadOnlyList<SynthesisChunk> Chunks);

    private bool StopRequested => Volatile.Read(ref _stop) != 0;

    public async Task<IReadOnlyList<CommittedChunk>> RunAsync()
    {
        // A cancellation from the caller or from CancelConversion must stop dispatch and commit
        // immediately, not wait for a running request to notice its token.
        using CancellationTokenRegistration registration =
            _cancellation.Token.Register(static state => ((ConversionRun)state!).RequestStop(), this);

        // No batch means the snapshot named no provider, which the workflow refuses before a run
        // exists; a bare worker here would walk into another provider's chunks.
        if (_identity.Providers.Count == 0)
            throw new ConversionFailedException(ConversionStage.Synthesis, "The snapshot names no provider.");

        // One task per non-empty group: the groups advance together, while every batch inside a
        // group runs after the previous one finished and released its provider's workers. The
        // group's last provider keeps its workers warm for the next run.
        Task[] groups = [.. Enum.GetValues<SynthesisGroup>()
            .Where(group => _batches.Any(batch => batch.Group == group))
            .Select(RunGroupAsync)];
        await Task.WhenAll(groups).ConfigureAwait(false);

        if (_failure is not null)
        {
            _recovery.WriteFailureBestEffort(RecoveryFailureFor(_failure));
            throw _failure;
        }
        if (_cancellation.IsCancellationRequested)
        {
            _recovery.WriteFailureBestEffort(failure: null);
            throw new OperationCanceledException("The conversion was cancelled.", _cancellation.Token);
        }
        ConversionFailedException? finalIdentityFailure = null;
        try
        {
            if (!IdentityHolds(null))
                finalIdentityFailure = _failure;
        }
        catch (ConversionFailedException thrown)
        {
            finalIdentityFailure = thrown;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            finalIdentityFailure = new ConversionFailedException(ConversionStage.Synthesis, ex.Message);
        }
        if (finalIdentityFailure is not null)
        {
            Interlocked.CompareExchange(ref _failure, finalIdentityFailure, null);
            RequestStop();
            ConversionFailedException failure = _failure!;
            _recovery.WriteFailureBestEffort(RecoveryFailureFor(failure));
            throw failure;
        }

        try
        {
            _recovery.Write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var failure = new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The unfinished-conversion record could not be written: {ex.Message}");
            _recovery.WriteFailureBestEffort(RecoveryFailureFor(failure));
            throw failure;
        }

        lock (_commitLock)
            return _committedChunks.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    /// <summary>
    /// Runs one group's batches in order, stopping before the next batch when the run was stopped.
    /// After a non-last batch it releases that provider's resident workers, even when the batch
    /// failed or was cancelled, so the next provider starts on a cleared provider. The group's
    /// last provider keeps its workers warm for the next run.
    /// </summary>
    private async Task RunGroupAsync(SynthesisGroup group)
    {
        SynthesisBatch[] batches = [.. _batches.Where(batch => batch.Group == group)];
        for (int index = 0; index < batches.Length; index++)
        {
            if (StopRequested)
                return;
            SynthesisBatch batch = batches[index];
            try
            {
                await RunBatchAsync(batch).ConfigureAwait(false);
            }
            finally
            {
                if (index < batches.Length - 1)
                    _providers.Resolve(batch.ProviderId)?.ReleaseWorkers();
            }
        }
    }

    /// <summary>
    /// Runs one provider's batch at that provider's width. A fallback voice's provider is
    /// released by its own batch boundary, not by the group of the role that fell back.
    /// </summary>
    private async Task RunBatchAsync(SynthesisBatch batch)
    {
        int position = -1;
        SynthesisChunk? Next()
        {
            int at = Interlocked.Increment(ref position);
            return at < batch.Chunks.Count ? batch.Chunks[at] : null;
        }

        Task[] workers = [.. Enumerable.Range(0, batch.Width).Select(_ => WorkerAsync(Next))];
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    /// <summary>
    /// One batch per participating provider that owns a chunk this run still synthesizes,
    /// ascending by chunk index. The chunks of a provider the identity does not name, and of a
    /// role with no voice, join the first section's batch, so the worker reports the missing voice
    /// instead of dropping the chunk. Batches are ordered by group, then by each provider's lowest
    /// chunk index, with the provider id as the deterministic tie-break.
    /// </summary>
    private IReadOnlyList<SynthesisBatch> BuildBatches()
    {
        if (_identity.Providers.Count == 0)
            return [];
        var owned = new Dictionary<string, List<SynthesisChunk>>(StringComparer.Ordinal);
        foreach (SynthesisChunk chunk in _chunks)
        {
            if (_alreadyCommitted.Contains(chunk.Index))
                continue;
            string? provider = ProviderFor(chunk);
            string owner = provider is not null && _identity.TrySection(provider) is not null
                ? provider
                : _identity.Providers[0].ProviderId;
            if (!owned.TryGetValue(owner, out List<SynthesisChunk>? chunks))
                owned[owner] = chunks = [];
            chunks.Add(chunk);
        }

        return
        [
            .. owned
                .Select(pair =>
                {
                    SynthesisProviderIdentity section = _identity.Section(pair.Key);
                    return new SynthesisBatch(
                        pair.Key, section.Group, Math.Max(1, section.UsableConcurrency), pair.Value);
                })
                .OrderBy(batch => batch.Group)
                .ThenBy(batch => batch.Chunks[0].Index)
                .ThenBy(batch => batch.ProviderId, StringComparer.Ordinal),
        ];
    }

    private async Task WorkerAsync(Func<SynthesisChunk?> next)
    {
        while (true)
        {
            if (StopRequested)
                return;
            SynthesisChunk? chunk = next();
            if (chunk is null)
                return;

            try
            {
                if (!IdentityHolds(chunk))
                    return;
                if (!await SynthesizeAndCommitAsync(chunk).ConfigureAwait(false))
                    return;
            }
            catch (OperationCanceledException)
            {
                RequestStop();
                return;
            }
            catch (Exception ex)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    RequestStop();
                    return;
                }
                RecordFailure(ex, chunk);
                return;
            }
        }
    }

    /// <summary>
    /// The provider that owns the chunk's batch. The batch is fixed when the workers start, so it
    /// follows the assigned voice even after the role switched to its fallback: the chunk a worker
    /// is already driving stays in the batch that dispatched it, and a switch never needs a second
    /// cursor over the plan.
    /// </summary>
    private string? ProviderFor(SynthesisChunk chunk) =>
        _voices.TryGetValue(chunk.Role, out VoiceReference? voice) ? voice.Provider : null;

    /// <summary>The one provider request shape: the frozen source text goes out in its cleaned,
    /// normalized, lexicon-applied speech form for this provider, so the chunk keeps its exact
    /// source hash while the provider never reads a trailing dash, comma, or ellipsis aloud. The
    /// request carries the attempt index and the work tree's anchors so a provider can pin voice
    /// identity and seed a retry deterministically.</summary>
    private TtsSynthesisRequest RequestFor(
        VoiceReference voice, SynthesisChunk chunk, string destination, int attemptIndex = 0) =>
        new(
            voice,
            SpeechText.ForProvider(chunk.Text, voice.Provider, _lexicon),
            destination,
            AttemptIndex: attemptIndex,
            TextHash: chunk.TextSha256,
            AnchorDirectory: _tree.Anchors);

    /// <summary>
    /// The frozen section of the provider that will synthesize this chunk. A chunk whose provider
    /// has no frozen section cannot be committed, because nothing records which audio it would be.
    /// </summary>
    private SynthesisProviderIdentity SectionFor(VoiceReference voice, SynthesisChunk chunk)
    {
        try
        {
            return _identity.Section(voice.Provider);
        }
        catch (ConversionFailedException failure)
        {
            throw new ConversionFailedException(
                failure.Stage, failure.Reason!, chunk.Index, chunk.ChunkId, chunk.Role);
        }
    }
}

/// <summary>The unfinished-conversion record: the checkpoint identity, the phase, the failure
/// when the attempt ended failed, every committed chunk in index order, every committed chapter
/// part, and the finalization state once the book metadata was attempted. A part entry exists
/// only after its file was validated; partial files are never recorded.</summary>
internal sealed record RecoveryDocument(
    int SchemaVersion,
    string ConversionId,
    string SnapshotSha256,
    string Phase,
    RecoveryFailure? Failure,
    IReadOnlyList<RecoveryChunk> Chunks,
    IReadOnlyList<RecoveryPart>? Parts = null,
    RecoveryFinalization? Finalization = null);

/// <summary>The durable finalization outcome: both DATA-root-relative metadata paths, the hash of
/// the metadata bytes, which copies are committed, and whether cleanup is still pending. Cleanup
/// never runs in this phase, so the conversion stays unfinished after finalization.</summary>
internal sealed record RecoveryFinalization(
    string AudioMetadataPath,
    string ParentMetadataPath,
    string ContentSha256,
    bool AudioCopyCommitted,
    bool ParentCopyCommitted,
    bool FinalizeComplete,
    bool CleanupPending);

internal sealed record RecoveryFailure(
    ConversionStage Stage, string? ChunkId, int? ChunkIndex, string? Role, string Reason);

internal sealed record RecoveryChunk(
    string ChunkId,
    int ChunkIndex,
    string InputFingerprint,
    string Provider,
    string VoiceId,
    string Profile,
    string RuntimeRevision,
    string RelativeNativePath,
    string ContentSha256,
    RecoveryFormat Format,
    double DurationSeconds,
    double? ActiveRmsDbfs = null,
    double? PeakDbfs = null,
    double? ActiveDurationSeconds = null);

internal sealed record RecoveryFormat(string Container, int SampleRateHz, int Channels, int? TargetBitrateBps);

/// <summary>One committed input of an exported part: the chunk identity and the content hash
/// that was encoded. The ordered list is the part's input-result identity.</summary>
internal sealed record RecoveryPartInput(string ChunkId, int ChunkIndex, string ContentSha256);

internal sealed record RecoveryPartFormat(
    string Container, string Codec, int SampleRateHz, int Channels, int NominalBitrateBps, int CompressionLevel);

/// <summary>One committed chapter part: naming identity, ordered inputs, output-policy identity,
/// the relative final path, content hash, declared format, and the measured duration. It is
/// written only after the final file has been probed, decoded, hashed, and moved into place.</summary>
internal sealed record RecoveryPart(
    string FileName,
    string RelativePath,
    int ChapterOrdinal,
    int SpineIndex,
    int PartIndex,
    int PartCount,
    int TrackNumber,
    string OutputPolicyIdentity,
    IReadOnlyList<RecoveryPartInput> Inputs,
    string ContentSha256,
    RecoveryPartFormat Format,
    double DurationSeconds);

/// <summary>One chunk's committed record; it repeats the recovery entry so a single file is
/// self-describing.</summary>
internal sealed record ChunkRecordDocument(int SchemaVersion, string ConversionId, RecoveryChunk Chunk);
