using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
namespace StoneText.App.Conversion;

/// <summary>
/// The audio-identity half of chunk validation: a committed file is reusable only while the frozen
/// provider, voice, profile, and runtime revision still match and the file itself still measures
/// as the recorded duration, format, and content hash.
/// </summary>
internal static class RecoveryAudioValidation
{
    private const double DurationToleranceSeconds = 0.05;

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

    internal static bool AudioMatches(string audioPath, RecoveryChunk entry)
    {
        NativeMp3Info? measured = NativeMp3Audio.TryMeasure(audioPath, out _);
        if (measured is null || measured.DurationSeconds <= 0)
            return false;
        if (Math.Abs(measured.DurationSeconds - entry.DurationSeconds) > DurationToleranceSeconds)
            return false;
        if (!string.Equals(entry.Format.Container, EdgeProvider.OutputContainer, StringComparison.Ordinal)
            || entry.Format.SampleRateHz != measured.SampleRateHz
            || entry.Format.Channels != measured.Channels
            || entry.Format.TargetBitrateBps != measured.BitrateBps)
        {
            return false;
        }
        return string.Equals(
            AtomicFile.Sha256HexOfFile(audioPath), entry.ContentSha256, StringComparison.OrdinalIgnoreCase);
    }

    internal static SynthesisChunk ToSynthesisChunk(SnapshotChunk chunk) =>
        new(chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256);
}
