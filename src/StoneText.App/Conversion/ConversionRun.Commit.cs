using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The commit half of the synthesis run: audio validation, the committed file and its record, and
/// the one failure path. A commit records the voice that actually synthesized the audio, so the
/// entry of a chunk a role voiced with its fallback names the offline provider that wrote it.
/// </summary>
internal sealed partial class ConversionRun
{
    /// <summary>
    /// Validates the audio, then commits it, its record, and the updated recovery under the commit
    /// lock. The voice is the one that actually synthesized the audio, which is the role's fallback
    /// voice for a chunk the role switched over, so the recovery entry and its fingerprint describe
    /// the provider that wrote the file. Returns false when a stop signal arrived or a commit
    /// problem was recorded, so the worker stops without starting another chunk.
    /// </summary>
    private bool Commit(
        SynthesisChunk chunk,
        string destination,
        SynthesisProviderIdentity section,
        VoiceReference voice,
        TtsSynthesisResult result)
    {
        NativeAudioInfo info;
        try
        {
            info = NativeAudio.Measure(destination, section.NativeFormat);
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
        if (!NativeAudio.MatchesFormat(section.NativeFormat, info))
        {
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                NativeAudio.DescribeFormatMismatch(section.NativeFormat, info),
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                TtsFailureCategory.Synthesis);
        }
        if (!string.Equals(result.Format.Profile, section.NativeFormat.Profile, StringComparison.Ordinal))
        {
            throw new ConversionFailedException(
                ConversionStage.Synthesis,
                $"The provider reported the native format '{result.Format.Profile}' for {chunk.ChunkId}, "
                + $"but the frozen conversion records '{section.NativeFormat.Profile}'.",
                chunk.Index,
                chunk.ChunkId,
                chunk.Role,
                TtsFailureCategory.Synthesis,
                isMismatch: true);
        }
        if (Math.Abs(info.DurationSeconds - result.DurationSeconds) > RecoveryAudioValidation.DurationToleranceSeconds)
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

            string relativePath = ConversionWorkTree.RelativeNativeAudio(chunk.ChunkId, info.Container);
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
                entry = new RecoveryChunk(
                    chunk.ChunkId,
                    chunk.Index,
                    Fingerprint(chunk, voice, section),
                    section.ProviderId,
                    voice.VoiceId,
                    section.NativeFormat.Profile,
                    section.RuntimeRevision,
                    relativePath,
                    AtomicFile.Sha256HexOfFile(audioPath),
                    new RecoveryFormat(
                        info.Container, info.SampleRateHz, info.Channels, info.TargetBitrateBps),
                    info.DurationSeconds);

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
                var committed = new CommittedChunk(
                    chunk, entry.RelativeNativePath, entry.ContentSha256, entry.DurationSeconds, voice);
                _committedChunks[chunk.Index] = committed;
                _committed?.Invoke(committed);
            }
            catch
            {
                AtomicFile.DeleteQuietly(audioPath);
                AtomicFile.DeleteQuietly(recordPath);
                throw;
            }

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
    /// The one chunk input fingerprint formula: the provider, voice, output profile, runtime
    /// revision, and frozen text hash joined with newlines, UTF-8, lowercase hex SHA-256. Commit
    /// and recovery validation both call it so the two can never drift.
    /// </summary>
    internal static string InputFingerprint(
        string providerId, string voiceId, string profile, string runtimeRevision, string textSha256) =>
        AtomicFile.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(string.Join(
            "\n", providerId, voiceId, profile, runtimeRevision, textSha256)));

    private static string Fingerprint(SynthesisChunk chunk, VoiceReference voice, SynthesisProviderIdentity section) =>
        InputFingerprint(
            section.ProviderId,
            voice.VoiceId,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            chunk.TextSha256);
}
