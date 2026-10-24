using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Workspace;

/// <summary>
/// Gate contract of the conversion workspace: one analysis attempt per conversion, fresh-import
/// invalidation, and the single-flight analysis run with its settle handshake.
/// </summary>
public sealed class ConversionWorkspaceGateTests
{
    [Fact]
    public void Gate_stays_open_until_marked_and_marking_is_idempotent()
    {
        var workspace = NewWorkspace();

        Assert.False(workspace.AnalysisAttempted);
        workspace.MarkAttempted();
        Assert.True(workspace.AnalysisAttempted);
        workspace.MarkAttempted();
        Assert.True(workspace.AnalysisAttempted);
    }

    [Fact]
    public void EnsureAttemptAllowed_admits_an_unattempted_conversion()
    {
        var workspace = NewWorkspace();

        workspace.EnsureAttemptAllowed("conv-fresh", hasCommittedResult: false);
    }

    [Fact]
    public void EnsureAttemptAllowed_refuses_an_attempted_conversion_with_the_backstop_message()
    {
        var workspace = NewWorkspace();
        workspace.MarkAttempted();

        AnalysisFailedException completed = Assert.Throws<AnalysisFailedException>(
            () => workspace.EnsureAttemptAllowed("conv-0001", hasCommittedResult: true));
        Assert.Contains(
            "Analysis already ran for conversion conv-0001 and completed; its review stays until a fresh import",
            completed.Message,
            StringComparison.Ordinal);
        Assert.Contains("import again for a fresh conversion identity", completed.Message, StringComparison.Ordinal);
        Assert.Equal(AnalysisFailureKind.WorkerReported, completed.Kind);

        AnalysisFailedException incomplete = Assert.Throws<AnalysisFailedException>(
            () => workspace.EnsureAttemptAllowed("conv-0002", hasCommittedResult: false));
        Assert.Contains(
            "Analysis already ran for conversion conv-0002 and did not complete cleanly",
            incomplete.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void CreateConversionTree_resets_the_gate_for_a_fresh_conversion()
    {
        var workspace = NewWorkspace();
        workspace.MarkAttempted();

        workspace.CreateConversionTree("00000000-0000-0000-0000-000000000003");

        Assert.False(workspace.AnalysisAttempted);
    }

    [Fact]
    public void BeginAnalysisRun_is_single_flight()
    {
        var workspace = NewWorkspace();

        Assert.False(workspace.IsAnalysisInFlight);
        using ConversionWorkspace.AnalysisRunScope run = workspace.BeginAnalysisRun();
        Assert.True(workspace.IsAnalysisInFlight);
        Assert.Throws<InvalidOperationException>(() => workspace.BeginAnalysisRun());
        Assert.True(workspace.IsAnalysisInFlight);
    }

    [Fact]
    public void Cancel_sets_the_scope_token_and_IsCancellationRequested()
    {
        var workspace = NewWorkspace();
        using ConversionWorkspace.AnalysisRunScope run = workspace.BeginAnalysisRun();

        Assert.False(run.IsCancellationRequested);
        run.Cancel();

        Assert.True(run.IsCancellationRequested);
        Assert.True(run.Token.IsCancellationRequested);
    }

    [Fact]
    public void Dispose_ends_the_run_and_raises_AnalysisSettled_exactly_once()
    {
        var workspace = NewWorkspace();
        int settled = 0;
        workspace.AnalysisSettled += () => settled++;

        var run = workspace.BeginAnalysisRun();
        run.Dispose();
        run.Dispose();

        Assert.False(workspace.IsAnalysisInFlight);
        Assert.Equal(1, settled);
    }

    [Fact]
    public void CancelAnalysis_is_a_no_op_when_idle()
    {
        var workspace = NewWorkspace();

        workspace.CancelAnalysis();

        Assert.False(workspace.IsAnalysisInFlight);
    }

    [Fact]
    public void CancelAnalysis_cancels_the_active_run()
    {
        var workspace = NewWorkspace();
        using ConversionWorkspace.AnalysisRunScope run = workspace.BeginAnalysisRun();

        workspace.CancelAnalysis();

        Assert.True(run.IsCancellationRequested);
    }

    private static ConversionWorkspace NewWorkspace()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("workspace-gate");
        return new ConversionWorkspace(Path.Combine(caseDirectory, "data"));
    }
}
