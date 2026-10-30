using StoneText.App.BookProcessing;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Workflow;

/// <summary>
/// The book's run gate at the workflow seam: one analysis run at a time and one conversion run at a
/// time, each published by the snapshot, cancelled through the workflow, and settled exactly once.
/// </summary>
public sealed class BookRunGateTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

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

    [Fact]
    public async Task A_started_conversion_publishes_its_run_until_it_settles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-run-gate-conversion");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            entered.TrySetResult();
            release.Task.Wait(cancellation);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 1);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(Wait);
            Assert.True(ready.Workflow.ReadSnapshot().ConversionInFlight);
        }
        finally
        {
            // A failed wait must not leave the provider blocked on the release gate.
            release.TrySetResult();
        }
        await run.WaitAsync(Wait);

        Assert.False(ready.Workflow.ReadSnapshot().ConversionInFlight);
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    private static BookWorkflow NewWorkflow() =>
        new(Path.Combine(WorkPaths.NewCaseDirectory("book-run-gate"), "data"));
}
