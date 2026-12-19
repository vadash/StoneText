using Serilog;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The retry and fallback half of the synthesis run. A retryable online provider failure retries
/// three times with bounded backoff and deterministic jitter before the chunk's role switches to
/// its reserved offline voice; a retryable local failure retries once. A role on fallback probes
/// its assigned voice once after the cooldown window and returns to it when the probe succeeds, so
/// a transient outage never abandons the primary voice for the rest of the book. The retry,
/// probe, and switch sit here so the dispatch loop stays small enough to read in one screen.
/// </summary>
internal sealed partial class ConversionRun
{
    private const int OnlineRetryCount = 3;
    private const int LocalRetryCount = 1;
    private static readonly long[] OnlineRetryBaseMilliseconds = [2000, 5000, 12000];

    private static readonly ILogger Log = Serilog.Log.ForContext<ConversionRun>();

    /// <summary>One synthesis attempt: the voice and section it used, its temporary file, and its result.</summary>
    private sealed record SynthesisAttempt(
        VoiceReference Voice,
        SynthesisProviderIdentity Section,
        string Destination,
        TtsSynthesisResult Result,
        int AttemptIndex);

    /// <summary>
    /// Synthesizes one chunk according to the role's fallback state. A role still on its assigned
    /// voice retries retryable failures, with bounded backoff when the provider needs the network,
    /// and switches to its reservation when its retries are exhausted. A role on fallback uses the
    /// fallback voice directly, except when its cooldown probe is due: that chunk tries the
    /// assigned voice once, restores it on success, and falls back on failure without another
    /// backoff sequence. Cancellation and refusals the provider would repeat are never retried and
    /// never fall back.
    /// </summary>
    private async Task<SynthesisAttempt> SynthesizeWithFallbackAsync(SynthesisChunk chunk, int baseAttempt = 0)
    {
        VoiceReference assigned = AssignedVoice(chunk);
        FallbackDecision fallback = _fallbacks.Decide(chunk.Role);
        if (fallback.Voice is { } fallbackVoice)
        {
            return fallback.Probe
                ? await ProbePrimaryAsync(chunk, assigned, fallbackVoice, baseAttempt).ConfigureAwait(false)
                : await SynthesizeFallbackAsync(chunk, fallbackVoice, baseAttempt).ConfigureAwait(false);
        }
        return await SynthesizePrimaryAsync(chunk, assigned, baseAttempt).ConfigureAwait(false);
    }

    /// <summary>
    /// Retries one chunk on its assigned voice while the provider's policy allows it. An online
    /// provider gets three retries, each after its deterministic backoff delay; a local provider
    /// gets one immediate retry. A chunk whose retries are exhausted switches its role to the
    /// reserved fallback voice and voices this chunk with it.
    /// </summary>
    private async Task<SynthesisAttempt> SynthesizePrimaryAsync(
        SynthesisChunk chunk, VoiceReference assigned, int baseAttempt)
    {
        bool online = _providers.Description(assigned.Provider)?.OnlineRequired == true;
        int retries = online ? OnlineRetryCount : LocalRetryCount;
        Exception? lastFailure = null;
        for (int retry = 0; retry <= retries; retry++)
        {
            int attemptIndex = baseAttempt + retry;
            SynthesisProviderIdentity section = SectionFor(assigned, chunk);
            string destination = DestinationFor(chunk, section);
            try
            {
                TtsSynthesisResult result = await SynthesizeAsync(assigned, chunk, destination, attemptIndex)
                    .ConfigureAwait(false);
                LogFallbackUse(chunk, assigned);
                return new SynthesisAttempt(assigned, section, destination, result, attemptIndex);
            }
            catch (Exception attemptFailure)
            {
                AtomicFile.DeleteQuietly(destination);
                if (!CanFallBack(assigned, attemptFailure) || StopRequested)
                    throw;
                lastFailure = attemptFailure;
            }
            if (retry == retries)
                break;
            if (online)
            {
                await _retryDelay(RetryDelayFor(chunk.Index, attemptIndex), _cancellation.Token)
                    .ConfigureAwait(false);
                _cancellation.Token.ThrowIfCancellationRequested();
                if (StopRequested)
                {
                    throw new OperationCanceledException(
                        "The conversion was stopped during synthesis retry backoff.", _cancellation.Token);
                }
            }
        }
        return await FallBackAsync(chunk, lastFailure!, assigned, baseAttempt).ConfigureAwait(false);
    }

    /// <summary>
    /// Switches the chunk's role to its reserved offline voice and voices this chunk with it. The
    /// first switch logs a Warning and reports the change for the Activity dock; a concurrent
    /// worker that finds the role already switched only counts its fallback chunk. A role with no
    /// reservation keeps the failure the assigned provider produced.
    /// </summary>
    private async Task<SynthesisAttempt> FallBackAsync(
        SynthesisChunk chunk, Exception failure, VoiceReference assigned, int baseAttempt)
    {
        (VoiceReference? fallback, bool switched) = _fallbacks.Switch(chunk.Role);
        if (fallback is null)
            throw failure;
        if (switched)
        {
            Log.Warning(
                "Chunk {ChunkId} of role {Role} switched to fallback voice {FallbackVoiceId} ({FallbackProvider}) after its assigned voice failed all retries.",
                chunk.ChunkId,
                chunk.Role,
                fallback.VoiceId,
                fallback.Provider);
            ReportFallbackChange(new FallbackChange(chunk.Role, fallback, Recovered: false));
        }
        else
        {
            _fallbacks.RecordFallbackChunk(chunk.Role);
        }
        return await SynthesizeFallbackAttemptAsync(chunk, fallback, failure, baseAttempt).ConfigureAwait(false);
    }

    /// <summary>
    /// One cooldown probe of the assigned voice. A success restores the role's assigned voice and
    /// reports the recovery; a failure restarts the cooldown window and voices this chunk with the
    /// fallback voice without running the backoff sequence again. A cancellation never counts as
    /// a failed probe.
    /// </summary>
    private async Task<SynthesisAttempt> ProbePrimaryAsync(
        SynthesisChunk chunk, VoiceReference assigned, VoiceReference fallback, int baseAttempt)
    {
        SynthesisProviderIdentity section = SectionFor(assigned, chunk);
        string destination = DestinationFor(chunk, section);
        try
        {
            TtsSynthesisResult result = await SynthesizeAsync(assigned, chunk, destination, baseAttempt)
                .ConfigureAwait(false);
            _fallbacks.CompleteProbe(chunk.Role, succeeded: true);
            Log.Information(
                "Role {Role} recovered: chunk {ChunkId} synthesized with its assigned voice {VoiceId} ({Provider}) and the cooldown probe succeeded.",
                chunk.Role,
                chunk.ChunkId,
                assigned.VoiceId,
                assigned.Provider);
            ReportFallbackChange(new FallbackChange(chunk.Role, fallback, Recovered: true));
            return new SynthesisAttempt(assigned, section, destination, result, baseAttempt);
        }
        catch (Exception probeFailure)
        {
            AtomicFile.DeleteQuietly(destination);
            _fallbacks.CompleteProbe(chunk.Role, succeeded: false);
            if (probeFailure is OperationCanceledException || StopRequested || _cancellation.IsCancellationRequested)
                throw;
            Log.Debug(
                "Role {Role} cooldown probe failed with {Reason}; the role stays on fallback voice {FallbackVoiceId} ({FallbackProvider}) and its cooldown restarts.",
                chunk.Role,
                probeFailure.Message,
                fallback.VoiceId,
                fallback.Provider);
            return await SynthesizeFallbackAttemptAsync(chunk, fallback, probeFailure, baseAttempt).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Voices one chunk with the role's reserved fallback voice, once. When a primary failure
    /// exists, a fallback failure names both failures in the typed synthesis error.
    /// </summary>
    private async Task<SynthesisAttempt> SynthesizeFallbackAsync(
        SynthesisChunk chunk, VoiceReference fallback, int baseAttempt) =>
        await SynthesizeFallbackAttemptAsync(chunk, fallback, primaryFailure: null, baseAttempt).ConfigureAwait(false);

    private async Task<SynthesisAttempt> SynthesizeFallbackAttemptAsync(
        SynthesisChunk chunk, VoiceReference fallback, Exception? primaryFailure, int baseAttempt)
    {
        SynthesisProviderIdentity section = SectionFor(fallback, chunk);
        string destination = DestinationFor(chunk, section);
        try
        {
            TtsSynthesisResult result = await SynthesizeAsync(fallback, chunk, destination, baseAttempt).ConfigureAwait(false);
            LogFallbackUse(chunk, fallback);
            return new SynthesisAttempt(fallback, section, destination, result, baseAttempt);
        }
        catch (Exception fallbackFailure) when (fallbackFailure is not OperationCanceledException)
        {
            AtomicFile.DeleteQuietly(destination);
            if (primaryFailure is null)
                throw;
            TtsFailureCategory? category = fallbackFailure switch
            {
                TtsFailedException typed => typed.Category,
                ConversionFailedException conversion => conversion.Category,
                _ => null,
            };
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The assigned voice could not synthesize {chunk.ChunkId} ({primaryFailure.Message}) and the "
                + $"fallback voice {fallback.VoiceId} ({fallback.Provider}) failed as well: {fallbackFailure.Message}",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                category);
        }
    }

    /// <summary>
    /// Names the chunk on the Debug line when the role's reserved fallback voice voiced it. A role
    /// stays on fallback across many chunks, so this line is written from the successful synthesis
    /// rather than only from the switch.
    /// </summary>
    private void LogFallbackUse(SynthesisChunk chunk, VoiceReference voice)
    {
        if (_fallbacks.Reserved(chunk.Role) is not { } reserved || reserved != voice)
            return;
        Log.Debug(
            "Chunk {ChunkId} of role {Role} was voiced by the fallback voice {FallbackVoiceId} ({FallbackProvider}).",
            chunk.ChunkId,
            chunk.Role,
            voice.VoiceId,
            voice.Provider);
    }

    /// <summary>
    /// The bounded backoff delay before a retry of the given attempt, derived only from the chunk
    /// index and attempt so a run's delays are reproducible. Online retry attempt zero waits two
    /// seconds, one five seconds, and two twelve seconds, each with up to 25 percent deterministic
    /// jitter.
    /// </summary>
    internal static TimeSpan RetryDelayFor(int chunkIndex, int attemptIndex)
    {
        int slot = Math.Clamp(attemptIndex, 0, OnlineRetryBaseMilliseconds.Length - 1);
        long baseMs = OnlineRetryBaseMilliseconds[slot];
        uint hash = unchecked(
            ((uint)chunkIndex * 2654435761u)
            ^ (((uint)attemptIndex * 2246822519u) + 0x9E3779B9u));
        hash ^= hash >> 15;
        hash = unchecked(hash * 2246822519u);
        hash ^= hash >> 13;
        double jitter = (hash & 0xFFFF) / 65535.0 * 0.25;
        return TimeSpan.FromMilliseconds(baseMs + (long)Math.Round(baseMs * jitter));
    }

    /// <summary>
    /// Reports one fallback transition through the runner's synchronous sink. The shared callback
    /// gate keeps the report serialized with committed-chunk reports, so a caller's progress
    /// observer never runs two callbacks at once.
    /// </summary>
    private void ReportFallbackChange(FallbackChange change)
    {
        if (_fallbackChanged is null)
            return;
        lock (_committedCallbackLock)
            _fallbackChanged(change);
    }

    /// <summary>
    /// Whether this chunk's failure may be retried and replaced. The assigned voice's provider
    /// declares whether its failures may be retried, and the failure must be one a retry might
    /// not repeat.
    /// </summary>
    private bool CanFallBack(VoiceReference voice, Exception failure) =>
        !_cancellation.IsCancellationRequested
        && failure is not OperationCanceledException
        && ProviderPolicy.FailureMayBeRetried(_providers.Description(voice.Provider), failure);

    /// <summary>
    /// Runs one provider request off the calling worker, so a provider's own blocking work never
    /// stalls the batch that dispatched it.
    /// </summary>
    private Task<TtsSynthesisResult> SynthesizeAsync(
        VoiceReference voice, SynthesisChunk chunk, string destination, int attemptIndex = 0)
    {
        ITtsProvider provider = _providers.Resolve(voice.Provider)
            ?? throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"No provider is wired for the voice {voice.VoiceId} ({voice.Provider}).",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role);
        var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
        TtsSynthesisSettings settings = SettingsFor(chunk);
        return Task.Run(
            () =>
            {
                using (requestCancellation)
                    return provider.Synthesize(
                        RequestFor(voice, chunk, destination, attemptIndex),
                        settings,
                        requestCancellation.Token);
            },
            CancellationToken.None);
    }

    /// <summary>The synthesis settings for one chunk: the frozen speed of the chunk's role, or
    /// the provider default when the checkpoint carries none or the default factor. A provider
    /// that cannot honor the speed rejects it visibly instead of synthesizing at another rate.</summary>
    private TtsSynthesisSettings SettingsFor(SynthesisChunk chunk)
    {
        if (_speeds is null
            || !_speeds.TryGetValue(chunk.Role, out double? speed)
            || speed is not { } factor
            || factor == 1.0)
            return TtsSynthesisSettings.Default;
        return new TtsSynthesisSettings { Speed = factor };
    }

    private string DestinationFor(SynthesisChunk chunk, SynthesisProviderIdentity section) =>
        AtomicFile.TemporarySibling(_tree.NativeAudioTemporary(chunk.ChunkId, section.NativeFormat.Container));
}
