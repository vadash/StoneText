using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The conversion status reports the failed stage, committed counts, checkpoint editability,
/// and synthesis request widths as screen facts.
/// </summary>
public sealed class ConversionStatusTextTests
{
    [Fact]
    public void A_checkpoint_failure_reports_its_stage_counts_and_editability()
    {
        ConversionStatus status = new(
            ConversionPhase.Failed,
            Stage: ConversionStage.Synthesis,
            CompletedChunks: 0,
            TotalChunks: 8,
            CompletedParts: 0,
            TotalParts: 0,
            Widths: SynthesisGroupWidths.None,
            Failure: new(
                ConversionStage.Checkpoint,
                ChunkIndex: null,
                ChunkId: null,
                Role: null,
                Reason: "the checkpoint could not be written"),
            FallbackChunks: 0,
            FallbackRoles: []);

        Assert.StartsWith(
            "Writing the conversion checkpoint failed:",
            status.StageText,
            StringComparison.Ordinal);
        Assert.Contains("0 of 8 chunks committed", status.StageText, StringComparison.Ordinal);
        Assert.Contains("editable", status.StageText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_synthesis_status_reports_phase_progress_and_group_widths()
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

        Assert.StartsWith("Synthesizing speech:", status.StageText, StringComparison.Ordinal);
        Assert.Contains("3 of 8 chunks committed", status.StageText, StringComparison.Ordinal);
        Assert.Contains("up to 3 requests in parallel", status.StageText, StringComparison.Ordinal);
        Assert.Contains("online 2", status.StageText, StringComparison.Ordinal);
        Assert.Contains("CPU 1", status.StageText, StringComparison.Ordinal);
        Assert.Contains("GPU 0", status.StageText, StringComparison.Ordinal);
    }

}
