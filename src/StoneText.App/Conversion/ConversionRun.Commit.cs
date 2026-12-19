using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Text;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The commit half of the synthesis run: audio validation, the committed file and its record, and
/// the one failure path. A commit records the voice that actually synthesized the audio, so the
/// entry of a chunk a role voiced with its fallback names the offline provider that wrote it.
/// </summary>
internal sealed partial class ConversionRun
{
    private CommittedAudioVerdict VerifyAttempt(SynthesisChunk chunk, SynthesisAttempt attempt) =>
        VerifyAttempt(chunk, attempt.Destination, attempt.Section, attempt.Voice, attempt.Result);

    /// <summary>
    /// Runs the one committed-audio decision for a fresh attempt in the speech form its provider
    /// received, so the speaking-rate gate counts the characters that were actually spoken.
    /// </summary>
    private CommittedAudioVerdict VerifyAttempt(
        SynthesisChunk chunk,
        string destination,
        SynthesisProviderIdentity section,
        VoiceReference voice,
        TtsSynthesisResult result)
    {
        VoiceReference assigned = AssignedVoice(chunk);
        VoiceReference? reserved = _fallbacks.Reserved(chunk.Role);
        var expectation = new CommittedAudioExpectation(
            chunk.ChunkId,
            chunk.TextSha256,
            assigned,
            SectionFor(assigned, chunk),
            reserved,
            reserved is null ? null : _identity.TrySection(reserved.Provider));
        var claim = new CommittedAudioClaim(
            voice,
            result.Format.Profile,
            section.RuntimeRevision,
            result.DurationSeconds,
            Recorded: false,
            RecordedFormat: null,
            InputFingerprint: null,
            RelativeNativePath: null,
            ContentSha256: null);
        return CommittedAudio.Verify(
            destination,
            expectation,
            claim,
            _sampleDecoder,
            SpeechText.ForProvider(chunk.Text, voice.Provider, _lexicon),
            _cancellation.Token);
    }

    /// <summary>
    /// Commits audio whose verdict already accepted it, under the commit lock. The best-attempt
    /// path reaches here with the facts its defective verdict carried, so a kept take never
    /// decodes twice.
    /// </summary>
    private bool CommitAccepted(
        SynthesisChunk chunk,
        string destination,
        SynthesisProviderIdentity section,
        VoiceReference voice,
        CommittedAudioFacts facts,
        bool qualityRetried = false,
        int attemptIndex = 0)
    {
        NativeAudioInfo info = facts.Measured;

        CommittedChunk committed;
        lock (_commitLock)
        {
            if (StopRequested)
            {
                AtomicFile.DeleteQuietly(destination);
                return false;
            }

            string audioPath = _tree.NativeAudio(chunk.ChunkId, info.Container);
            string recordPath = _tree.NativeRecord(chunk.ChunkId);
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
                entry = RecoveryEntryFor(chunk, section, voice, facts, info);

                if (StopRequested)
                {
                    AtomicFile.DeleteQuietly(audioPath);
                    AtomicFile.DeleteQuietly(destination);
                    return false;
                }
                AtomicFile.WriteAllBytesAtomic(
                    recordPath,
                    ConversionJson.SerializeToUtf8(new ChunkRecordDocument(1, _recovery.ConversionId, entry)),
                    overwrite: false);
                _recovery.CommitChunk(entry);
                committed = new CommittedChunk(
                    chunk,
                    entry.RelativeNativePath,
                    entry.ContentSha256,
                    entry.DurationSeconds,
                    voice,
                    entry.ActiveRmsDbfs,
                    entry.PeakDbfs,
                    entry.ActiveDurationSeconds,
                    facts.SpeakingRateCharsPerSecond,
                    qualityRetried,
                    attemptIndex);
                _committedChunks[chunk.Index] = committed;
            }
            catch
            {
                AtomicFile.DeleteQuietly(audioPath);
                AtomicFile.DeleteQuietly(recordPath);
                throw;
            }
        }

        if (_committed is not null)
        {
            // The commit lock is released first so a callback failure cannot roll back the commit.
            // A separate gate keeps callbacks serialized for the runner's non-atomic progress count.
            lock (_committedCallbackLock)
                _committed(committed);
        }
        return true;
    }

    /// <summary>The recovery entry one accepted take commits with: the frozen identity facts and
    /// the measured format and loudness the record carries.</summary>
    private static RecoveryChunk RecoveryEntryFor(
        SynthesisChunk chunk,
        SynthesisProviderIdentity section,
        VoiceReference voice,
        CommittedAudioFacts facts,
        NativeAudioInfo info) =>
        new(
            chunk.ChunkId,
            chunk.Index,
            facts.InputFingerprint,
            section.ProviderId,
            voice.VoiceId,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            facts.RelativeNativePath,
            facts.ContentSha256,
            new RecoveryFormat(
                info.Container, info.SampleRateHz, info.Channels, info.TargetBitrateBps),
            info.DurationSeconds,
            facts.ActiveRmsDbfs,
            facts.PeakDbfs,
            facts.ActiveDurationSeconds);

    private void RecordFailure(Exception failure, SynthesisChunk chunk)
    {
        ConversionFailedException typed = failure switch
        {
            ConversionFailedException conversion => conversion,
            InvalidNativeAudioException invalid => new ConversionFailedException(
                ConversionStage.Synthesis, invalid.Message, chunk.Index, chunk.ChunkId, chunk.Role),
            TtsFailedException provider => new ConversionFailedException(
                ConversionStage.Synthesis, provider.Message, chunk.Index, chunk.ChunkId, chunk.Role, provider.Category),
            _ => new ConversionFailedException(
                ConversionStage.Synthesis, failure.Message, chunk.Index, chunk.ChunkId, chunk.Role),
        };
        if (Interlocked.CompareExchange(ref _failure, typed, null) is null)
            RequestStop();
    }

    private bool IdentityHolds(SynthesisChunk? nextChunk)
    {
        // A mid-conversion check only re-reads the providers this run commits with, so a provider
        // that was never participating cannot fail a conversion it does not take part in.
        if (_currentIdentity(_providerIds).AudioDifference(_identity) is not { } difference)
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

    private static RecoveryFailure RecoveryFailureFor(ConversionFailedException failure) =>
        new(failure.Stage, failure.ChunkId, failure.ChunkIndex, failure.Role, failure.Reason!);

    /// <summary>
    /// The voice the chunk's role was assigned in the frozen cast. Every chunk was planned from an
    /// assigned role, so a role without a voice cannot be committed at all.
    /// </summary>
    private VoiceReference AssignedVoice(SynthesisChunk chunk) =>
        _voices.TryGetValue(chunk.Role, out VoiceReference? voice)
            ? voice
            : throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"No voice is assigned to {chunk.Role}.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role);

    /// <summary>
    /// The visible failure of a verdict that did not accept the audio. A conflict with the frozen
    /// identity stops the conversion as a mismatch, because regenerating under it would mix the
    /// conversion; a repair is an ordinary synthesis failure.
    /// </summary>
    private static ConversionFailedException CommitFailure(CommittedAudioVerdict verdict, SynthesisChunk chunk)
    {
        string reason = verdict switch
        {
            CommittedAudioVerdict.Conflict conflict => conflict.Reason,
            CommittedAudioVerdict.Repair repair => repair.Reason,
            _ => throw new InvalidOperationException("An accepted verdict carries no failure reason."),
        };
        return new ConversionFailedException(
            ConversionStage.Synthesis,
            reason,
            chunk.Index,
            chunk.ChunkId,
            chunk.Role,
            TtsFailureCategory.Synthesis,
            isMismatch: verdict is CommittedAudioVerdict.Conflict);
    }
}
