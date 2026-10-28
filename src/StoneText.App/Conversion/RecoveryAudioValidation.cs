using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The audio-identity half of chunk validation: a committed file is reusable only while the frozen
/// provider, voice, profile, and runtime revision still match and the file itself still measures as
/// the recorded duration, container, format, and content hash. The frozen format is the one the
/// snapshot records for that chunk's provider, so the record and the file must both agree with it
/// and an MP3 chunk can never pass as a WAV one or the other way round.
/// </summary>
internal static class RecoveryAudioValidation
{
    internal const double DurationToleranceSeconds = 0.05;

    internal static void RequireSameIdentity(
        string field, string expected, string actual, SnapshotChunk chunk)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
            return;
        throw new ConversionFailedException(
            ConversionStage.Synthesis,
            $"The committed audio for {chunk.ChunkId} was recorded with {field} '{actual}', but the frozen conversion uses '{expected}'. Restore the original inputs or discard the unfinished conversion.",
            chunk.Index,
            chunk.ChunkId,
            chunk.Role,
            isMismatch: true);
    }

    /// <summary>
    /// Whether a committed file still is the audio its record describes: the record's container and
    /// format facts are the frozen provider's, the file measures under that container's own
    /// measurer, the measured duration agrees within tolerance, the measured shape is the recorded
    /// one, and the content hash still matches.
    /// </summary>
    internal static bool AudioMatches(string audioPath, RecoveryChunk entry, TtsAudioFormat frozenFormat)
    {
        if (!string.Equals(entry.Format.Container, frozenFormat.Container, StringComparison.Ordinal)
            || entry.Format.SampleRateHz != frozenFormat.SampleRateHz
            || entry.Format.Channels != frozenFormat.Channels
            || entry.Format.TargetBitrateBps != frozenFormat.TargetBitrateBps)
        {
            return false;
        }
        NativeAudioInfo? measured = NativeAudio.TryMeasure(audioPath, frozenFormat, out _);
        if (measured is null || measured.DurationSeconds <= 0)
            return false;
        if (Math.Abs(measured.DurationSeconds - entry.DurationSeconds) > DurationToleranceSeconds)
            return false;
        if (!NativeAudio.MatchesFormat(frozenFormat, measured))
            return false;
        return string.Equals(
            AtomicFile.Sha256HexOfFile(audioPath), entry.ContentSha256, StringComparison.OrdinalIgnoreCase);
    }

    internal static SynthesisChunk ToSynthesisChunk(SnapshotChunk chunk) =>
        new(chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256);
}
