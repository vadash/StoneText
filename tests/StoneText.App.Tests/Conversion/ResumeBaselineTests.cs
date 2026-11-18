using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The resume baseline seam: one derivation reads a validated recovery and the record it came
/// from, and names the work a resumed run reuses, the work it still synthesizes, and the point
/// the record reached. A fresh start is the empty baseline, which reuses nothing and synthesizes
/// every chunk.
/// </summary>
public sealed class ResumeBaselineTests
{
    [Fact]
    public void A_fully_committed_validation_derives_a_baseline_with_no_remaining_synthesis()
    {
        SynthesisChunk[] chunks =
            [ChapterPartPlannerTests.Chunk(0, 0, 100), ChapterPartPlannerTests.Chunk(1, 0, 100)];
        CommittedChunk[] committed =
            [Committed(chunks[0], 1.0), Committed(chunks[1], 2.0)];
        RecoveryChunk[] entries = [.. committed.Select(Entry)];
        RecoveryPart part = Part();
        RecoveryFinalization finalization = Finalization();
        var recovery = new RecoveryDocument(
            1, "conversion", "snapshot-sha", ConversionRecoveryLedger.ExportPhase, null,
            entries, [part], finalization);
        var validation = new RecoveryValidation(entries, committed);

        (ResumeBaseline baseline, IReadOnlyList<SynthesisChunk> remaining) =
            ResumeBaseline.Derive(validation, recovery, chunks);

        Assert.False(baseline.Synthesize);
        Assert.Empty(remaining);
        Assert.Equal(validation.Committed, baseline.Chunks);
        Assert.Equal(validation.Entries, baseline.Entries);
        Assert.Equal(recovery.Parts, baseline.Parts);
        Assert.Equal(recovery.Phase, baseline.Phase);
        Assert.Equal(recovery.Finalization, baseline.Finalization);
    }

    [Fact]
    public void A_partly_committed_validation_keeps_synthesis_and_names_the_missing_chunk()
    {
        SynthesisChunk[] chunks =
        [
            ChapterPartPlannerTests.Chunk(0, 0, 100),
            ChapterPartPlannerTests.Chunk(1, 0, 100),
            ChapterPartPlannerTests.Chunk(2, 0, 100),
        ];
        CommittedChunk[] committed = [Committed(chunks[0], 1.0), Committed(chunks[2], 2.0)];
        RecoveryChunk[] entries = [.. committed.Select(Entry)];
        var recovery = new RecoveryDocument(
            1, "conversion", "snapshot-sha", ConversionRecoveryLedger.TtsPhase, null, entries);
        var validation = new RecoveryValidation(entries, committed);
        SynthesisChunk[] expectedRemaining = [chunks[1]];

        (ResumeBaseline baseline, IReadOnlyList<SynthesisChunk> remaining) =
            ResumeBaseline.Derive(validation, recovery, chunks);

        Assert.True(baseline.Synthesize);
        Assert.Equal(expectedRemaining, remaining);
    }

    [Fact]
    public void The_empty_baseline_synthesizes_every_chunk_and_carries_no_recorded_work()
    {
        ResumeBaseline baseline = ResumeBaseline.Empty;

        Assert.True(baseline.Synthesize);
        Assert.Empty(baseline.Chunks);
        Assert.Empty(baseline.Entries);
        Assert.Empty(baseline.Parts);
        Assert.Null(baseline.Phase);
        Assert.Null(baseline.Finalization);
    }

    private static CommittedChunk Committed(SynthesisChunk chunk, double durationSeconds) =>
        new(
            chunk,
            $"native/{chunk.ChunkId}.opus",
            $"content-{chunk.ChunkId}",
            durationSeconds,
            new VoiceReference(EdgeProvider.ProviderId, "voice-narrator"));

    private static RecoveryChunk Entry(CommittedChunk committed) =>
        new(
            committed.Chunk.ChunkId,
            committed.Chunk.Index,
            committed.Chunk.TextSha256,
            committed.Voice!.Provider,
            committed.Voice.VoiceId,
            "profile",
            "runtime",
            committed.RelativeNativePath,
            committed.ContentSha256,
            new RecoveryFormat("ogg", 48000, 1, null),
            committed.DurationSeconds);

    private static RecoveryPart Part() =>
        new(
            "000100.opus",
            "book/000100.opus",
            0,
            0,
            0,
            1,
            1,
            "policy",
            [],
            "part-sha",
            new RecoveryPartFormat("ogg", "opus", 48000, 1, 96000, 7),
            1.0);

    private static RecoveryFinalization Finalization() =>
        new("book/audio.json", "book/book.json", "metadata-sha", true, true, true, false);
}
