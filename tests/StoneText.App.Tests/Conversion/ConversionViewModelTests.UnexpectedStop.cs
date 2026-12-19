using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// A stop the workflow did not type: the status records the failure line and the screen shows
/// that same text, so an exception outside the typed failures still names what stopped.
/// </summary>
public sealed partial class ConversionViewModelTests
{
    [Fact]
    public async Task A_start_failure_the_workflow_did_not_type_is_the_status_failure_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-unexpected-start");
        const string message = "The synthesis identity reader stopped.";
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            identitySource: _ => throw new InvalidOperationException(message));
        var model = TestViewModels.MainWindow(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        await model.StartConversionAsync();

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.Equal($"The conversion failed: {message}", status.FailureText);
        Assert.Equal(status.FailureText, model.ConversionFailureText);
        Assert.Equal(model.ConversionFailureText, Assert.Single(failures));
    }

    [Fact]
    public async Task A_resume_failure_the_workflow_did_not_type_is_the_status_failure_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-unexpected-resume");
        const string message = "The synthesis identity reader stopped.";
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow workflow = ReadyWorkflow.Open(
            ready.DataRoot,
            provider,
            identitySource: _ => throw new InvalidOperationException(message));
        var model = TestViewModels.MainWindow(workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        await model.ResumeConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.Equal($"The resumed conversion failed: {message}", status.FailureText);
        Assert.Equal(status.FailureText, model.ConversionFailureText);
        Assert.Equal(model.ConversionFailureText, Assert.Single(failures));
    }
}
