using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Workflow;

/// <summary>
/// The book's analysis run gate at the workflow seam: one run at a time, published by the snapshot,
/// cancelled through the workflow, and settled exactly once. The conversion run's publication and
/// single-flight rule are proven once, in the synthesis run suite.
/// </summary>
public sealed class BookRunGateTests
{
    [Fact]
    public void BeginAnalysisRun_is_single_flight_and_the_snapshot_publishes_it()
    {
        BookWorkflow workflow = NewWorkflow();

        Assert.False(workflow.ReadSnapshot().AnalysisInFlight);
        using BookState.RunScope run = workflow.BeginAnalysisRun();
        Assert.True(workflow.ReadSnapshot().AnalysisInFlight);

        Assert.Throws<InvalidOperationException>(() => workflow.BeginAnalysisRun());
        Assert.True(workflow.ReadSnapshot().AnalysisInFlight);
    }

    [Fact]
    public void Disposing_the_scope_clears_the_flag_and_raises_AnalysisSettled_once()
    {
        BookWorkflow workflow = NewWorkflow();
        int settled = 0;
        workflow.AnalysisSettled += () => settled++;

        BookState.RunScope run = workflow.BeginAnalysisRun();
        run.Dispose();
        run.Dispose();

        Assert.False(workflow.ReadSnapshot().AnalysisInFlight);
        Assert.Equal(1, settled);
    }

    [Fact]
    public void CancelAnalysis_is_a_no_op_when_idle_and_cancels_the_active_scope()
    {
        BookWorkflow workflow = NewWorkflow();

        workflow.CancelAnalysis();
        Assert.False(workflow.ReadSnapshot().AnalysisInFlight);

        using BookState.RunScope run = workflow.BeginAnalysisRun();
        workflow.CancelAnalysis();

        Assert.True(run.IsCancellationRequested);
        Assert.True(run.Token.IsCancellationRequested);
    }

    private static BookWorkflow NewWorkflow() =>
        BookWorkflowFixture.Open(Path.Combine(WorkPaths.NewCaseDirectory("book-run-gate"), "data"));
}
