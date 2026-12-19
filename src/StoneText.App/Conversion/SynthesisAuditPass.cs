using Serilog;
using StoneText.App.Persistence;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Text;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// One Whisper transcription of a committed chunk's audio, as the audit pass consumes it: the
/// transcript text only. The production binding runs the isolated STT worker's
/// <c>transcribe_only</c> op; a test binds a scripted transcript in its place. Disposing the
/// transcriber stops its worker, which is what makes the GPU handoff with the TTS providers safe.
/// </summary>
internal interface ISynthesisTranscriber : IDisposable
{
    Task<string> TranscribeAsync(string audioPath, CancellationToken cancellation);
}

/// <summary>
/// The production transcriber: one STT session over the bundled worker, launched through the
/// voice helper's launch facts. The session loads the Whisper model once and serves every chunk
/// of the audit batch; disposing it stops the worker process before any regeneration starts.
/// </summary>
internal sealed class SttSynthesisTranscriber(
    SttWorkerClient client,
    JobObject job,
    string pythonExecutable,
    string workerScript,
    string workingDirectory) : ISynthesisTranscriber
{
    public async Task<string> TranscribeAsync(string audioPath, CancellationToken cancellation)
    {
        string correlationId = Guid.NewGuid().ToString("D");
        SttTranscribeOnlyResult result = await client.TranscribeOnlyAsync(
            new SttWorkerRunOptions
            {
                PythonExecutable = pythonExecutable,
                WorkerScript = workerScript,
                WorkingDirectory = workingDirectory,
                RequestLine = SttProtocol.TranscribeOnlyRequest(correlationId, audioPath),
                CorrelationId = correlationId,
                HandshakeTimeout = TimeSpan.FromSeconds(60),
                TotalTimeout = TimeSpan.FromMinutes(10),
                ExitTimeout = TimeSpan.FromSeconds(60),
                CancelGracePeriod = TimeSpan.FromSeconds(30),
            },
            cancellation).ConfigureAwait(false);
        return result.Transcript;
    }

    public void Dispose()
    {
        client.Dispose();
        job.Dispose();
    }
}

/// <summary>
/// The post-synthesis verification half of the synthesis run. Freshly committed chunks are
/// audited against a Whisper transcript of their own audio after every synthesis batch finished:
/// TTS workers are released before the transcriber opens, the transcriber is disposed before a
/// failed chunk regenerates, and the workers are released again before a regenerated take is
/// re-audited, because the GPU groups never share the card with Whisper. A failing chunk gets at
/// most two regeneration takes at advancing attempt indexes; a passing take replaces the
/// committed chunk in the work tree and the recovery ledger, and when every take still fails the
/// lowest-WER take is kept and named through the audit-kept callback.
/// </summary>
internal sealed partial class ConversionRun
{
    private const int MaxAuditRetries = 2;

    private const double FlaggedMinSpeakingRate = 8.0;

    private const double FlaggedMaxSpeakingRate = 22.0;

    private static readonly ILogger AuditLog = Serilog.Log.ForContext<ConversionRun>();

    private sealed record AuditTake(SynthesisAttempt? Attempt, CommittedAudioFacts? Facts);

    private sealed class AuditPending(
        CommittedChunk committed, double originalWordErrorRate)
    {
        public CommittedChunk Committed { get; } = committed;

        public double OriginalWordErrorRate { get; } = originalWordErrorRate;

        public List<(double WordErrorRate, AuditTake Take)> Takes { get; } = [];

        public int NextAttempt { get; set; } = committed.LastAttemptIndex + 1;
    }

    /// <summary>
    /// Audits the chunks this run freshly committed and returns their final committed forms, with
    /// every audited replacement swapped in. The caller holds chapter export until this settles,
    /// so an exported part always carries a verified take. A null transcriber or a chunk the
    /// transcriber cannot read keeps its committed take untouched.
    /// </summary>
    internal async Task<IReadOnlyList<CommittedChunk>> AuditFreshChunksAsync(
        IReadOnlyList<CommittedChunk> fresh,
        Action<SynthesisChunk>? auditKept)
    {
        if (_verifySynthesis == VerifySynthesisMode.Off || _createTranscriber is null)
            return fresh;
        List<CommittedChunk> candidates = [.. fresh.Where(IsAuditCandidate)];
        if (candidates.Count == 0)
            return fresh;

        var finalByIndex = fresh.ToDictionary(chunk => chunk.Chunk.Index);
        var pending = new List<AuditPending>();
        ReleaseAllProviderWorkers();
        using (ISynthesisTranscriber? transcriber = CreateTranscriberOrNull())
        {
            if (transcriber is null)
                return fresh;
            foreach (CommittedChunk candidate in candidates)
            {
                string audioPath = CommittedAudioPath(candidate);
                TranscriptAuditResult? result = await AuditFileAsync(
                    transcriber, candidate.Chunk, candidate.Voice?.Provider, audioPath)
                    .ConfigureAwait(false);
                if (result is { Passed: false })
                    pending.Add(new AuditPending(candidate, result.WordErrorRate));
            }
        }
        if (pending.Count == 0)
            return fresh;

        for (int round = 0; round < MaxAuditRetries && pending.Count > 0; round++)
        {
            var staged = new List<(AuditPending Pending, AuditTake Take)>();
            foreach (AuditPending entry in pending)
            {
                AuditTake take = await SynthesizeAuditTakeAsync(entry.Committed.Chunk, entry.NextAttempt++)
                    .ConfigureAwait(false);
                if (take.Attempt is not null)
                    entry.NextAttempt = Math.Max(entry.NextAttempt, take.Attempt.AttemptIndex + 1);
                staged.Add((entry, take));
            }
            ReleaseAllProviderWorkers();

            var winners = new List<(AuditPending Pending, AuditTake Take)>();
            using (ISynthesisTranscriber? transcriber = CreateTranscriberOrNull())
            {
                if (transcriber is null)
                {
                    foreach ((_, AuditTake take) in staged)
                        DeleteTake(take);
                    return finalByIndex.Values.OrderBy(chunk => chunk.Chunk.Index).ToArray();
                }
                foreach ((AuditPending entry, AuditTake take) in staged)
                {
                    if (take.Attempt is null)
                    {
                        entry.Takes.Add((double.PositiveInfinity, take));
                        continue;
                    }
                    TranscriptAuditResult? result = await AuditFileAsync(
                        transcriber,
                        entry.Committed.Chunk,
                        take.Attempt.Voice.Provider,
                        take.Attempt.Destination).ConfigureAwait(false);
                    if (result is { Passed: true })
                        winners.Add((entry, take));
                    else
                        entry.Takes.Add((result?.WordErrorRate ?? double.PositiveInfinity, take));
                }
            }

            foreach ((AuditPending entry, AuditTake take) in winners)
            {
                finalByIndex[entry.Committed.Chunk.Index] = CommitReplacement(entry.Committed.Chunk, take);
                pending.Remove(entry);
            }
        }

        foreach (AuditPending entry in pending)
        {
            (double _, AuditTake? bestTake) = entry.Takes.Aggregate(
                (WordErrorRate: entry.OriginalWordErrorRate, Take: (AuditTake?)null),
                (best, candidate) => candidate.WordErrorRate < best.WordErrorRate
                    ? (candidate.WordErrorRate, candidate.Take)
                    : best);
            foreach ((_, AuditTake take) in entry.Takes)
            {
                if (!ReferenceEquals(take, bestTake))
                    DeleteTake(take);
            }
            if (bestTake is not null)
                finalByIndex[entry.Committed.Chunk.Index] = CommitReplacement(entry.Committed.Chunk, bestTake);
            AuditLog.Warning(
                "Chunk {ChunkId} kept its lowest-WER take after every audited take failed verification.",
                entry.Committed.Chunk.ChunkId);
            auditKept?.Invoke(entry.Committed.Chunk);
        }

        return finalByIndex.Values.OrderBy(chunk => chunk.Chunk.Index).ToArray();
    }

    private bool IsAuditCandidate(CommittedChunk committed) => _verifySynthesis switch
    {
        VerifySynthesisMode.Local => GroupOf(committed) != SynthesisGroup.Online,
        VerifySynthesisMode.Flagged => committed.QualityRetried
            || committed.SpeakingRateCharsPerSecond is { } rate
                && (rate < FlaggedMinSpeakingRate || rate > FlaggedMaxSpeakingRate),
        _ => false,
    };

    private SynthesisGroup? GroupOf(CommittedChunk committed) =>
        committed.Voice is { } voice
            ? _identity.TrySection(voice.Provider)?.Group
            : null;

    private string CommittedAudioPath(CommittedChunk committed)
    {
        string provider = committed.Voice?.Provider
            ?? throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The committed chunk {committed.Chunk.ChunkId} names no provider to audit.",
                committed.Chunk.Index,
                committed.Chunk.ChunkId,
                committed.Chunk.Role);
        return _tree.NativeAudio(
            committed.Chunk.ChunkId, _identity.Section(provider).NativeFormat.Container);
    }

    private async Task<TranscriptAuditResult?> AuditFileAsync(
        ISynthesisTranscriber transcriber,
        SynthesisChunk chunk,
        string? providerId,
        string audioPath)
    {
        string transcript;
        try
        {
            transcript = await transcriber.TranscribeAsync(audioPath, _cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            AuditLog.Warning(
                failure,
                "Synthesis verification could not transcribe chunk {ChunkId}; the committed take is kept.",
                chunk.ChunkId);
            return null;
        }
        string expected = SpeechText.ForProvider(chunk.Text, providerId, _lexicon);
        return TranscriptAudit.Compare(expected, transcript);
    }

    private async Task<AuditTake> SynthesizeAuditTakeAsync(SynthesisChunk chunk, int attemptIndex)
    {
        SynthesisAttempt attempt;
        try
        {
            attempt = await SynthesizeWithFallbackAsync(chunk, baseAttempt: attemptIndex)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure) when (!StopRequested && !_cancellation.IsCancellationRequested)
        {
            AuditLog.Warning(
                failure,
                "Synthesis verification could not regenerate chunk {ChunkId}; the committed take stays eligible.",
                chunk.ChunkId);
            return new AuditTake(null, null);
        }

        CommittedAudioVerdict verdict = VerifyAttempt(chunk, attempt);
        return verdict switch
        {
            CommittedAudioVerdict.Accepted accepted => new AuditTake(attempt, accepted.Facts),
            CommittedAudioVerdict.Repair { Playable: true, Facts: { } facts } => new(attempt, facts),
            CommittedAudioVerdict.Repair => Unplayable(attempt),
            CommittedAudioVerdict.Conflict => throw CommitFailure(verdict, chunk),
            _ => Unplayable(attempt),
        };

        static AuditTake Unplayable(SynthesisAttempt attempt)
        {
            AtomicFile.DeleteQuietly(attempt.Destination);
            return new AuditTake(null, null);
        }
    }

    /// <summary>
    /// Swaps one audited replacement into the work tree and the recovery ledger: the staged file
    /// moves over the committed audio, its record is rewritten, and the ledger entry is replaced,
    /// so no reader ever sees two takes of one chunk.
    /// </summary>
    private CommittedChunk CommitReplacement(SynthesisChunk chunk, AuditTake take)
    {
        SynthesisAttempt attempt = take.Attempt!;
        CommittedAudioFacts facts = take.Facts!;
        CommittedChunk committed;
        lock (_commitLock)
        {
            string audioPath = _tree.NativeAudio(chunk.ChunkId, attempt.Section.NativeFormat.Container);
            string recordPath = _tree.NativeRecord(chunk.ChunkId);
            File.Move(attempt.Destination, audioPath, overwrite: true);
            RecoveryChunk entry = RecoveryEntryFor(chunk, attempt.Section, attempt.Voice, facts, facts.Measured);
            AtomicFile.WriteAllBytesAtomic(
                recordPath,
                ConversionJson.SerializeToUtf8(new ChunkRecordDocument(1, _recovery.ConversionId, entry)),
                overwrite: true);
            _recovery.ReplaceChunk(entry);
            committed = new CommittedChunk(
                chunk,
                entry.RelativeNativePath,
                entry.ContentSha256,
                entry.DurationSeconds,
                attempt.Voice,
                entry.ActiveRmsDbfs,
                entry.PeakDbfs,
                entry.ActiveDurationSeconds,
                facts.SpeakingRateCharsPerSecond,
                QualityRetried: true,
                attempt.AttemptIndex);
            _committedChunks[chunk.Index] = committed;
        }
        return committed;
    }

    private ISynthesisTranscriber? CreateTranscriberOrNull()
    {
        if (_createTranscriber is null)
            return null;
        try
        {
            return _createTranscriber();
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            AuditLog.Warning(
                failure,
                "Synthesis verification is unavailable; freshly committed chunks are kept without an audit.");
            return null;
        }
    }

    private void ReleaseAllProviderWorkers()
    {
        foreach (string providerId in _providerIds)
            _providers.Resolve(providerId)?.ReleaseWorkers();
    }

    private static void DeleteTake(AuditTake take)
    {
        if (take.Attempt is not null)
            AtomicFile.DeleteQuietly(take.Attempt.Destination);
    }
}
