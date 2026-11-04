using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The shell's one automatic screen move: a successful analysis hands the user to Review, and
/// only while Book is the screen they were on, so a failure or a screen they chose stays put.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    private static async Task<MainWindowViewModel> ImportedModelAsync(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot))
        {
            PickEpubPath = () => epub,
        };
        await model.ImportAsync();
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        return model;
    }

    [Fact]
    public async Task A_successful_analysis_advances_the_book_screen_to_review()
    {
        MainWindowViewModel model = await ImportedModelAsync(WorkPaths.NewCaseDirectory("analysis-auto-advance"));
        Assert.Equal(AppScreen.Book, model.ActiveScreen);

        await model.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.NotEmpty(model.ReviewRows);
        Assert.Equal(AppScreen.Review, model.ActiveScreen);
        Assert.True(model.IsReviewActive);
    }

    [Fact]
    public async Task A_successful_analysis_leaves_another_active_screen_alone()
    {
        MainWindowViewModel model = await ImportedModelAsync(WorkPaths.NewCaseDirectory("analysis-auto-advance-other"));
        model.ShowScreen(AppScreen.Settings);

        await model.AnalyzeAsync();

        Assert.Equal(AppScreen.Settings, model.ActiveScreen);
    }
}
