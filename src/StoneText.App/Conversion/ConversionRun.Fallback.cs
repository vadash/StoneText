using Serilog;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The retry and fallback half of the synthesis run. One chunk is retried once when its provider
/// declares that its failures may be retried, and a role whose retry failed as well speaks with
/// its reserved offline voice for the rest of the run, this failing chunk included. The retry and
/// the switch sit here so the dispatch loop stays small enough to read in one screen.
/// </summary>
internal sealed partial class ConversionRun
{
    private static readonly ILogger Log = Serilog.Log.ForContext<ConversionRun>();

    /// <summary>One synthesis attempt: the voice and section it used, its temporary file, and its result.</summary>
    private sealed record SynthesisAttempt(
        VoiceReference Voice,
        SynthesisProviderIdentity Section,
        string Destination,
        TtsSynthesisResult Result,
        int AttemptIndex);

    /// <summary>
    /// Synthesizes one chunk, retrying once when the provider declares its failures may be
    /// retried and the failure is one a retry might not repeat. A retry that fails as well
    /// switches the chunk's role to its reserved offline voice, which the switch records for
    /// every later chunk of that role, and the failing chunk is voiced by the fallback
    /// immediately so no planned text is lost. A provider that declares no retry, a cancellation,
    /// and a refusal the provider would repeat are never retried and never fall back: those keep
    /// the single attempt and the recorded failure.
    /// </summary>
    private async Task<SynthesisAttempt> SynthesizeWithFallbackAsync(SynthesisChunk chunk, int baseAttempt = 0)
    {
        VoiceReference voice = VoiceFor(chunk);
        SynthesisProviderIdentity section = SectionFor(voice, chunk);
        string destination = DestinationFor(chunk, section);
        try
        {
            TtsSynthesisResult result = await SynthesizeAsync(voice, chunk, destination, baseAttempt)
                .ConfigureAwait(false);
            LogFallbackUse(chunk, voice);
            return new SynthesisAttempt(voice, section, destination, result, baseAttempt);
        }
        catch (Exception failure)
        {
            // A temporary file must never outlive an attempt that is not handed to the commit path.
            AtomicFile.DeleteQuietly(destination);
            if (!CanFallBack(voice, failure) || StopRequested)
                throw;
        }

        // The retry needs its own file: the failed attempt may have written into the first one.
        string retryDestination = DestinationFor(chunk, section);
        try
        {
            TtsSynthesisResult result = await SynthesizeAsync(voice, chunk, retryDestination, baseAttempt + 1)
                .ConfigureAwait(false);
            LogFallbackUse(chunk, voice);
            return new SynthesisAttempt(voice, section, retryDestination, result, baseAttempt + 1);
        }
        catch (Exception retryFailure)
        {
            AtomicFile.DeleteQuietly(retryDestination);
            if (!CanFallBack(voice, retryFailure) || StopRequested)
                throw;
            return await FallBackAsync(chunk, retryFailure).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Switches the chunk's role to its reserved offline voice and voices this chunk with it. The
    /// switch is per role, so every later chunk of the role reads the same reservation. A role
    /// with no reservation keeps the failure the online provider produced.
    /// </summary>
    private async Task<SynthesisAttempt> FallBackAsync(SynthesisChunk chunk, Exception failure)
    {
        VoiceReference? fallback = _fallbacks.SwitchTo(chunk.Role);
        if (fallback is null)
            throw failure;
        SynthesisProviderIdentity section = SectionFor(fallback, chunk);
        string destination = DestinationFor(chunk, section);
        try
        {
            TtsSynthesisResult result = await SynthesizeAsync(fallback, chunk, destination).ConfigureAwait(false);
            LogFallbackUse(chunk, fallback);
            return new SynthesisAttempt(fallback, section, destination, result, 0);
        }
        catch (Exception fallbackFailure) when (fallbackFailure is not OperationCanceledException)
        {
            AtomicFile.DeleteQuietly(destination);
            TtsFailureCategory? category = fallbackFailure switch
            {
                TtsFailedException typed => typed.Category,
                ConversionFailedException conversion => conversion.Category,
                _ => null,
            };
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The assigned voice could not synthesize {chunk.ChunkId} ({failure.Message}) and the "
                + $"fallback voice {fallback.VoiceId} ({fallback.Provider}) failed as well: {fallbackFailure.Message}",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                category);
        }
    }

    /// <summary>
    /// Names the chunk on the Debug line when the role's reserved fallback voice voiced it. A role
    /// switches once and every later chunk reads the switched voice, so this line is written from
    /// the successful synthesis rather than only from the switch.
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
        return Task.Run(
            () =>
            {
                using (requestCancellation)
                    return provider.Synthesize(
                        RequestFor(voice, chunk, destination, attemptIndex),
                        TtsSynthesisSettings.Default,
                        requestCancellation.Token);
            },
            CancellationToken.None);
    }

    private string DestinationFor(SynthesisChunk chunk, SynthesisProviderIdentity section) =>
        AtomicFile.TemporarySibling(_tree.NativeAudioTemporary(chunk.ChunkId, section.NativeFormat.Container));
}
