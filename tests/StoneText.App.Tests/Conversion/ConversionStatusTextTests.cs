using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The conversion status owns the sentence the screen shows: an attempt that wrote no checkpoint
/// leaves the book editable, and a synthesis line names the run's per-group request widths.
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
    public void A_synthesis_status_names_the_per_group_widths()
    {
        ConversionStatus status = new(
            ConversionPhase.Synthesizing,
            Stage: ConversionStage.Synthesis,
            CompletedChunks: 3,
            TotalChunks: 8,
            CompletedParts: 0,
            TotalParts: 0,
            Widths: new SynthesisGroupWidths(2, 1, 0),
            Failure: null,
            FallbackChunks: 0,
            FallbackRoles: []);

        Assert.Equal(
            "Synthesizing speech: 3 of 8 chunks committed. "
                + "up to 3 requests in parallel (online 2, CPU 1, GPU 0).",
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
            Widths: SynthesisGroupWidths.None,
            Failure: failure,
            FallbackChunks: 0,
            FallbackRoles: [])
        {
            CheckpointWritten = checkpointWritten,
        };
}
