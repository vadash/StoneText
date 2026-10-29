using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>One committed chunk: the planned text, the committed audio, and the facts the
/// recovery record carries for it.</summary>
internal sealed record CommittedChunk(
    SynthesisChunk Chunk,
    string RelativeNativePath,
    string ContentSha256,
    double DurationSeconds,
    VoiceReference? Voice = null);

/// <summary>
/// The bounded synthesis run over the frozen checkpoint. Each participating provider owns one lane
/// as wide as that provider's own usable concurrency, so two providers advance at the same time and
/// neither waits for the other's ceiling. A chunk commits only when its audio passes the native
/// profile check. A failure or cancellation stops dispatch, signals running requests through their
/// real cancellation token, keeps every committed chunk, and records the outcome in recovery.json.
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
    private readonly IReadOnlyList<SynthesisLane> _lanes;
    private readonly CancellationTokenSource _cancellation;
    private readonly Action<CommittedChunk>? _committed;

    private readonly object _commitLock = new();
    private readonly Dictionary<int, CommittedChunk> _committedChunks = [];
    private readonly HashSet<int> _seeded = [];
    private ConversionFailedException? _failure;
    private int _stop;

    public ConversionRun(
        TtsProviderRegistry providers,
        IReadOnlyList<SynthesisChunk> chunks,
        IReadOnlyDictionary<string, VoiceReference> voices,
        FallbackPlan fallbacks,
        ConversionWorkTree tree,
        ConversionRecoveryLedger recovery,
        SynthesisIdentity identity,
        Func<IReadOnlyCollection<string>, SynthesisIdentity> currentIdentity,
        CancellationTokenSource cancellation,
        Action<CommittedChunk>? committed = null)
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
        _lanes = identity.Lanes();
        _cancellation = cancellation;
        _committed = committed;
        SeedExisting(_recovery.Chunks);
    }

    /// <summary>
    /// Seeds the validated committed chunks of a resumed conversion. A seeded index is never
    /// dispatched again, and the returned and reported commit counts include it, so the run
    /// covers the whole snapshot even though it only synthesizes the missing chunks.
    /// </summary>
    private void SeedExisting(IReadOnlyList<RecoveryChunk> existing)
    {
        foreach (RecoveryChunk entry in existing.OrderBy(candidate => candidate.ChunkIndex))
        {
            if (entry.ChunkIndex < 0 || entry.ChunkIndex >= _chunks.Count)
                continue;
            SynthesisChunk chunk = _chunks[entry.ChunkIndex];
            if (!string.Equals(chunk.ChunkId, entry.ChunkId, StringComparison.Ordinal))
                continue;
            _seeded.Add(entry.ChunkIndex);
            _committedChunks[entry.ChunkIndex] = new CommittedChunk(
                chunk,
                entry.RelativeNativePath,
                entry.ContentSha256,
                entry.DurationSeconds,
                new VoiceReference(entry.Provider, entry.VoiceId));
        }
    }

    private bool StopRequested => Volatile.Read(ref _stop) != 0;

    public async Task<IReadOnlyList<CommittedChunk>> RunAsync()
    {
        // A cancellation from the caller or from CancelConversion must stop dispatch and commit
        // immediately, not wait for a running request to notice its token.
        using CancellationTokenRegistration registration =
            _cancellation.Token.Register(static state => ((ConversionRun)state!).RequestStop(), this);

        // One position per lane, shared by that lane's workers, so a lane's width is parallelism
        // and not a second copy of the same plan. A seeded index needs no request, and another
        // lane's index is stepped over without being consumed, because only the lane it belongs
        // to may claim it.
        Task[] workers = _lanes
            .SelectMany((lane, laneIndex) =>
            {
                int position = -1;
                int Next()
                {
                    while (true)
                    {
                        int index = Interlocked.Increment(ref position);
                        if (index >= _chunks.Count)
                            return -1;
                        if (_seeded.Contains(index))
                            continue;
                        if (LaneIndexFor(_chunks[index]) != laneIndex)
                            continue;
                        return index;
                    }
                }
                return Enumerable.Range(0, lane.Width).Select(_ => WorkerAsync(Next));
            })
            .ToArray();
        // No lane means the snapshot named no provider, which the workflow refuses before a run
        // exists; a bare worker here would walk into another provider's chunks.
        if (workers.Length == 0)
            throw new ConversionFailedException(ConversionStage.Synthesis, "The snapshot names no provider.");
        await Task.WhenAll(workers).ConfigureAwait(false);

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
        if (!IdentityHolds(null))
        {
            _recovery.WriteFailureBestEffort(RecoveryFailureFor(_failure!));
            throw _failure!;
        }

        lock (_commitLock)
            return _committedChunks.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    private async Task WorkerAsync(Func<int> next)
    {
        while (true)
        {
            if (StopRequested)
                return;
            int index = next();
            if (index < 0)
                return;
            if (!IdentityHolds(_chunks[index]))
                return;

            SynthesisChunk chunk = _chunks[index];
            SynthesisAttempt? attempt = null;
            try
            {
                attempt = await SynthesizeWithFallbackAsync(chunk).ConfigureAwait(false);
                if (!Commit(chunk, attempt.Destination, attempt.Section, attempt.Voice, attempt.Result))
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
            finally
            {
                // The attempt that was not committed is the only file left to remove: a commit
                // moves the audio out of the temporary area before it returns true.
                if (attempt is not null)
                    AtomicFile.DeleteQuietly(attempt.Destination);
            }
        }
    }

    /// <summary>
    /// The lane that owns a chunk: the lane of the provider the chunk's voice names. A chunk whose
    /// role has no voice belongs to no provider, so the first lane claims it and the worker reports
    /// the missing voice instead of dropping the chunk silently. A provider with no lane is the
    /// same case, because a chunk no section describes cannot be committed either.
    /// </summary>
    private int LaneIndexFor(SynthesisChunk chunk)
    {
        string? provider = ProviderFor(chunk);
        for (int lane = 0; lane < _lanes.Count; lane++)
        {
            if (string.Equals(_lanes[lane].ProviderId, provider, StringComparison.Ordinal))
                return lane;
        }
        return 0;
    }

    /// <summary>
    /// The provider that owns the chunk's lane. The lane is fixed when the workers start, so it
    /// follows the assigned voice even after the role switched to its fallback: the chunk a worker
    /// is already driving stays in the lane that dispatched it, and a switch never needs a second
    /// cursor over the plan.
    /// </summary>
    private string? ProviderFor(SynthesisChunk chunk) =>
        _voices.TryGetValue(chunk.Role, out VoiceReference? voice) ? voice.Provider : null;

    /// <summary>
    /// The voice that synthesizes this chunk now: the role's reserved offline voice once the role
    /// switched, and the assigned voice until then. Reading the switch here is what makes the
    /// switch reach every later chunk of the role, including the chunks of other workers.
    /// </summary>
    private VoiceReference VoiceFor(SynthesisChunk chunk)
    {
        if (!_voices.TryGetValue(chunk.Role, out VoiceReference? voice))
        {
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"No voice is assigned to {chunk.Role}.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role);
        }
        return _fallbacks.Switched(chunk.Role) ?? voice;
    }

    private static TtsSynthesisRequest RequestFor(VoiceReference voice, SynthesisChunk chunk, string destination) =>
        new(voice, chunk.Text, destination);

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
    double DurationSeconds);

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
