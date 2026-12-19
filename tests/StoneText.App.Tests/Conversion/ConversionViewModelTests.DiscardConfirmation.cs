using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The discard control sits beside Resume and deletes working data, so the view model asks for
/// confirmation first. A declined prompt changes nothing; an accepted prompt keeps the existing
/// cleanup path and clears the offer.
/// </summary>
public sealed partial class ConversionViewModelTests
{
    [Fact]
    public async Task Discarding_an_unfinished_conversion_waits_for_confirmation()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-discard-confirm");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        int prompts = 0;
        string? asked = null;
        var model = TestViewModels.MainWindow(
            ready.Workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot),
            confirmDiscard: message =>
            {
                prompts++;
                asked = message;
                return false;
            });
        string workRoot = ready.Tree.Root;
        Assert.True(model.DiscardConversionCommand.CanExecute(null));

        await model.DiscardConversionAsync();

        UnfinishedConversion offer = ready.Workflow.ReadSnapshot().Unfinished!;
        Assert.Equal(1, prompts);
        Assert.Contains(offer.BookFileName, asked, StringComparison.Ordinal);
        Assert.Contains($"{offer.CommittedChunks} of {offer.TotalChunks} chunks", asked, StringComparison.Ordinal);
        Assert.NotNull(ready.Workflow.ReadSnapshot().Unfinished);
        Assert.True(Directory.Exists(workRoot));
        Assert.True(model.IsRecoveryOffered);
    }

    [Fact]
    public async Task Confirmed_discard_removes_the_unfinished_conversion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-discard-confirmed");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var model = TestViewModels.MainWindow(
            ready.Workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot),
            confirmDiscard: _ => true);
        string workRoot = ready.Tree.Root;

        await model.DiscardConversionAsync();

        Assert.Null(ready.Workflow.ReadSnapshot().Unfinished);
        Assert.Null(ready.Workflow.ReadSnapshot().Import);
        Assert.False(Directory.Exists(workRoot));
        Assert.False(model.IsRecoveryOffered);
    }
}
