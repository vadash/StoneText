using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The conversion status owns the sentence the screen shows. A failed or cancelled attempt that
/// wrote no checkpoint leaves the book editable, while one that wrote a checkpoint is unfinished,
/// so the record tells the two apart without a reader passing it a boolean.
/// </summary>
public sealed class ConversionStatusTextTests
{
    [Fact]
    public void A_failed_attempt_without_a_checkpoint_says_nothing_was_written()
    {
        ConversionStatus status = Status(
            ConversionPhase.Failed,
            new ConversionFailure(
                ConversionStage.Checkpoint,
                ChunkIndex: null,
                ChunkId: null,
                Role: null,
                Reason: "the checkpoint could not be written"),
            completedChunks: 0,
            totalChunks: 8);

        Assert.Equal(
            "Writing the conversion checkpoint failed: 0 of 8 chunks committed; "
                + "nothing was written and the book stays editable.",
            status.StageText);
    }

    [Fact]
    public void A_cancelled_attempt_after_the_checkpoint_is_unfinished()
    {
        ConversionStatus status = Status(
            ConversionPhase.Cancelled,
            failure: null,
            completedChunks: 1,
            totalChunks: 8,
            checkpointWritten: true);

        Assert.Equal(
            "Conversion cancelled: 1 of 8 chunks committed; the conversion is unfinished.",
            status.StageText);
    }

    private static ConversionStatus Status(
        ConversionPhase phase,
        ConversionFailure? failure,
        int completedChunks,
        int totalChunks,
        bool checkpointWritten = false) =>
        new(
            phase,
            Stage: ConversionStage.Synthesis,
            completedChunks,
            totalChunks,
            CompletedParts: 0,
            TotalParts: 0,
            RequestedConcurrency: 2,
            EffectiveConcurrency: 2,
            ConcurrencyCapped: false,
            Failure: failure,
            FallbackChunks: 0,
            FallbackRoles: [])
        {
            CheckpointWritten = checkpointWritten,
        };
}
