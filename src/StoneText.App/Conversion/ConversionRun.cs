using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>One committed chunk: the planned text, the committed audio, and the facts the
/// recovery record carries for it.</summary>
internal sealed record CommittedChunk(SynthesisChunk Chunk, string RelativeNativePath, string ContentSha256, double DurationSeconds);

/// <summary>
/// The bounded synthesis run over the frozen checkpoint. Exactly the effective worker count of
/// requests is in flight at most, dispatch follows the chunk order, and a chunk commits only when
/// its audio passes the native profile check. A failure or cancellation stops dispatch, signals
/// running requests through their real cancellation token, keeps every committed chunk, and
/// records the outcome in recovery.json.
/// </summary>
internal sealed class ConversionRun
{
    private readonly IEdgeSpeechProvider _provider;
    private readonly IReadOnlyList<SynthesisChunk> _chunks;
    private readonly IReadOnlyDictionary<string, VoiceReference> _voices;
    private readonly string _workRoot;
    private readonly string _conversionId;
    private readonly string _snapshotSha256;
    private readonly SynthesisIdentity _identity;
    private readonly Func<SynthesisIdentity> _currentIdentity;
    private readonly int _effectiveConcurrency;
    private readonly CancellationTokenSource _cancellation;
    private readonly Action<int>? _committed;
    private readonly string _recoveryPath;

    private readonly object _commitLock = new();
    private readonly List<RecoveryChunk> _entries = [];
    private readonly Dictionary<int, CommittedChunk> _committedChunks = [];
    private readonly HashSet<int> _seeded = [];
    private ConversionFailedException? _failure;
    private int _stop;
    private int _next = -1;

    public ConversionRun(
        IEdgeSpeechProvider provider,
        IReadOnlyList<SynthesisChunk> chunks,
        IReadOnlyDictionary<string, VoiceReference> voices,
        string workRoot,
        string conversionId,
        string snapshotSha256,
        SynthesisIdentity identity,
        Func<SynthesisIdentity> currentIdentity,
        int effectiveConcurrency,
        CancellationTokenSource cancellation,
        Action<int>? committed = null,
        IReadOnlyList<RecoveryChunk>? existing = null)
    {
        _provider = provider;
        _chunks = chunks;
        _voices = voices;
        _workRoot = workRoot;
        _conversionId = conversionId;
        _snapshotSha256 = snapshotSha256;
        _identity = identity;
        _currentIdentity = currentIdentity;
        _effectiveConcurrency = Math.Max(1, effectiveConcurrency);
        _cancellation = cancellation;
        _committed = committed;
        _recoveryPath = ConversionWorkspace.RecoveryPath(workRoot);
        SeedExisting(existing);
    }

    /// <summary>
    /// Seeds the validated committed chunks of a resumed conversion. A seeded index is never
    /// dispatched again, and the returned and reported commit counts include it, so the run
    /// covers the whole snapshot even though it only synthesizes the missing chunks.
    /// </summary>
    private void SeedExisting(IReadOnlyList<RecoveryChunk>? existing)
    {
        if (existing is null)
            return;
        foreach (RecoveryChunk entry in existing.OrderBy(candidate => candidate.ChunkIndex))
        {
            if (entry.ChunkIndex < 0 || entry.ChunkIndex >= _chunks.Count)
                continue;
            SynthesisChunk chunk = _chunks[entry.ChunkIndex];
            if (!string.Equals(chunk.ChunkId, entry.ChunkId, StringComparison.Ordinal))
                continue;
            _seeded.Add(entry.ChunkIndex);
            _entries.Add(entry);
            _committedChunks[entry.ChunkIndex] = new CommittedChunk(
                chunk, entry.RelativeNativePath, entry.ContentSha256, entry.DurationSeconds);
        }
    }

    private bool StopRequested => Volatile.Read(ref _stop) != 0;

    /// <summary>Writes the unfinished-conversion record before the first request: the snapshot is
    /// the checkpoint, and this file makes the committed work discoverable even after a crash.</summary>
    public static void WriteInitialRecovery(string recoveryPath, string conversionId, string snapshotSha256) =>
        AtomicFile.WriteAllBytesAtomic(
            recoveryPath,
            ConversionJson.SerializeToUtf8(new RecoveryDocument(1, conversionId, snapshotSha256, "tts", null, [])),
            overwrite: false);

    public async Task<IReadOnlyList<CommittedChunk>> RunAsync()
    {
        // A cancellation from the caller or from CancelConversion must stop dispatch and commit
        // immediately, not wait for a running request to notice its token.
        using CancellationTokenRegistration registration =
            _cancellation.Token.Register(static state => ((ConversionRun)state!).RequestStop(), this);

        Task[] workers = Enumerable.Range(0, Math.Min(_effectiveConcurrency, Math.Max(1, _chunks.Count)))
            .Select(_ => WorkerAsync())
            .ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);

        if (_failure is not null)
        {
            WriteRecoveryBestEffort(_failure);
            throw _failure;
        }
        if (_cancellation.IsCancellationRequested)
        {
            WriteRecoveryBestEffort(failure: null);
            throw new OperationCanceledException("The conversion was cancelled.", _cancellation.Token);
        }
        if (!IdentityHolds(null))
        {
            WriteRecoveryBestEffort(_failure);
            throw _failure!;
        }

        lock (_commitLock)
            return _committedChunks.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    private async Task WorkerAsync()
    {
        while (true)
        {
            if (StopRequested)
                return;
            int index = Interlocked.Increment(ref _next);
            if (index >= _chunks.Count)
                return;
            if (_seeded.Contains(index))
                continue;
            if (!IdentityHolds(_chunks[index]))
                return;

            SynthesisChunk chunk = _chunks[index];
            string destination = AtomicFile.TemporarySibling(
                ConversionWorkspace.NativeAudioPath(_workRoot, chunk.ChunkId));
            try
            {
                using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
                EdgeSynthesisResult result = await Task.Run(
                        () => _provider.Synthesize(RequestFor(chunk, destination), EdgeSynthesisSettings.Default, requestCancellation.Token),
                        CancellationToken.None)
                    .ConfigureAwait(false);
                if (!Commit(chunk, destination, result))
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
                AtomicFile.DeleteQuietly(destination);
            }
        }
    }

    private EdgeSynthesisRequest RequestFor(SynthesisChunk chunk, string destination)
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
        return new EdgeSynthesisRequest(voice, chunk.Text, destination);
    }

    /// <summary>
    /// Validates the audio, then commits it, its record, and the updated recovery under the commit
    /// lock. Returns false when a stop signal arrived or a commit problem was recorded, so the
    /// worker stops without starting another chunk.
    /// </summary>
    private bool Commit(SynthesisChunk chunk, string destination, EdgeSynthesisResult result)
    {
        NativeMp3Info info;
        try
        {
            info = NativeMp3Audio.Measure(destination);
        }
        catch (InvalidNativeAudioException failure)
        {
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                failure.Message,
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                TtsFailureCategory.Synthesis);
        }
        if (Math.Abs(info.DurationSeconds - result.DurationSeconds) > 0.05)
        {
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The audio for {chunk.ChunkId} measures {info.DurationSeconds:0.###} s, "
                + $"but the provider declared {result.DurationSeconds:0.###} s.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                TtsFailureCategory.Synthesis);
        }

        lock (_commitLock)
        {
            if (StopRequested)
            {
                AtomicFile.DeleteQuietly(destination);
                return false;
            }

            string audioPath = ConversionWorkspace.NativeAudioPath(_workRoot, chunk.ChunkId);
            string recordPath = ConversionWorkspace.NativeRecordPath(_workRoot, chunk.ChunkId);
            if (File.Exists(audioPath))
            {
                throw new ConversionFailedException(
                    ConversionStage.Synthesis,
                    $"A native file already exists for {chunk.ChunkId}; the conversion never overwrites committed audio.",
                    chunk.Index,
                    chunk.ChunkId,
                    chunk.Role);
            }
            File.Move(destination, audioPath);

            RecoveryChunk? entry = null;
            try
            {
                entry = new RecoveryChunk(
                    chunk.ChunkId,
                    chunk.Index,
                    Fingerprint(chunk, _voices[chunk.Role]),
                    _identity.ProviderId,
                    _voices[chunk.Role].VoiceId,
                    _identity.OutputProfile,
                    _identity.RuntimeRevision,
                    RelativeNativePath(chunk.ChunkId),
                    AtomicFile.Sha256HexOfFile(audioPath),
                    new RecoveryFormat(
                        EdgeProvider.OutputContainer, info.SampleRateHz, info.Channels, info.BitrateBps),
                    info.DurationSeconds);

                if (StopRequested)
                {
                    AtomicFile.DeleteQuietly(audioPath);
                    AtomicFile.DeleteQuietly(destination);
                    return false;
                }
                AtomicFile.WriteAllBytesAtomic(
                    recordPath,
                    ConversionJson.SerializeToUtf8(new ChunkRecordDocument(1, _conversionId, entry)),
                    overwrite: false);
                _entries.Add(entry);
                WriteRecovery(failure: null);
                _committedChunks[chunk.Index] = new CommittedChunk(
                    chunk, entry.RelativeNativePath, entry.ContentSha256, entry.DurationSeconds);
            }
            catch
            {
                AtomicFile.DeleteQuietly(audioPath);
                AtomicFile.DeleteQuietly(recordPath);
                if (entry is not null)
                    _entries.Remove(entry);
                throw;
            }

            _committed?.Invoke(_entries.Count);
            return true;
        }
    }

    private void RecordFailure(Exception failure, SynthesisChunk chunk)
    {
        ConversionFailedException typed = failure switch
        {
            ConversionFailedException conversion => conversion,
            InvalidNativeAudioException invalid => new ConversionFailedException(
                ConversionStage.Synthesis, invalid.Message, chunk.Index, chunk.ChunkId, chunk.Role),
            EdgeFailedException edge => new ConversionFailedException(
                ConversionStage.Synthesis, edge.Message, chunk.Index, chunk.ChunkId, chunk.Role, edge.Category),
            _ => new ConversionFailedException(
                ConversionStage.Synthesis, failure.Message, chunk.Index, chunk.ChunkId, chunk.Role),
        };
        if (Interlocked.CompareExchange(ref _failure, typed, null) is null)
            RequestStop();
    }

    private bool IdentityHolds(SynthesisChunk? nextChunk)
    {
        if (_currentIdentity().AudioDifference(_identity) is not { } difference)
            return true;
        var mismatch = new ConversionFailedException(
            ConversionStage.Synthesis,
            $"The synthesis profile changed mid-conversion: {difference.Field} was '{difference.Expected}', "
            + $"now '{difference.Actual}'. Restore the original inputs or discard and restart the conversion.",
            nextChunk?.Index,
            nextChunk?.ChunkId,
            nextChunk?.Role,
            isMismatch: true);
        if (Interlocked.CompareExchange(ref _failure, mismatch, null) is null)
            RequestStop();
        return false;
    }

    private void RequestStop()
    {
        Interlocked.Exchange(ref _stop, 1);
        _cancellation.Cancel();
    }

    /// <summary>
    /// Rewrites the recovery record atomically. On the terminal path a write failure never
    /// replaces the outcome already being reported; a commit path uses the throwing overload so a
    /// chunk is never left on disk without its recovery entry.
    /// </summary>
    private void WriteRecoveryBestEffort(ConversionFailedException? failure)
    {
        try
        {
            WriteRecovery(failure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void WriteRecovery(ConversionFailedException? failure)
    {
        RecoveryFailure? recorded = failure is null
            ? null
            : new RecoveryFailure(failure.Stage, failure.ChunkId, failure.ChunkIndex, failure.Role, failure.Reason!);
        RecoveryDocument document = new(1, _conversionId, _snapshotSha256, "tts", recorded,
            [.. _entries.OrderBy(entry => entry.ChunkIndex)]);
        AtomicFile.WriteAllBytesAtomic(_recoveryPath, ConversionJson.SerializeToUtf8(document), overwrite: true);
    }

    /// <summary>
    /// The one chunk input fingerprint formula: the provider, voice, output profile, runtime
    /// revision, and frozen text hash joined with newlines, UTF-8, lowercase hex SHA-256. Commit
    /// and recovery validation both call it so the two can never drift.
    /// </summary>
    internal static string InputFingerprint(
        string providerId, string voiceId, string profile, string runtimeRevision, string textSha256) =>
        AtomicFile.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(string.Join(
            "\n", providerId, voiceId, profile, runtimeRevision, textSha256)));

    private string Fingerprint(SynthesisChunk chunk, VoiceReference voice) =>
        InputFingerprint(_identity.ProviderId, voice.VoiceId, _identity.OutputProfile, _identity.RuntimeRevision, chunk.TextSha256);

    private static string RelativeNativePath(string chunkId) => "native/" + chunkId + ".mp3";
}

/// <summary>The unfinished-conversion record: the checkpoint identity, the phase, the failure when
/// the attempt ended failed, and every committed chunk in index order.</summary>
internal sealed record RecoveryDocument(
    int SchemaVersion,
    string ConversionId,
    string SnapshotSha256,
    string Phase,
    RecoveryFailure? Failure,
    IReadOnlyList<RecoveryChunk> Chunks);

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

internal sealed record RecoveryFormat(string Container, int SampleRateHz, int Channels, int TargetBitrateBps);

/// <summary>One chunk's committed record; it repeats the recovery entry so a single file is
/// self-describing.</summary>
internal sealed record ChunkRecordDocument(int SchemaVersion, string ConversionId, RecoveryChunk Chunk);
