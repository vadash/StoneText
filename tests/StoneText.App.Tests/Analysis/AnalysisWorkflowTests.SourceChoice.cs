using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The Book screen's attribution-source choice at the ViewModel seam: offline BookNLP selected by
/// default with today's Analyze path unchanged, QA on and streaming off seeded from the
/// configuration, both toggles persisting through the document, and the online option disabled
/// with a reason while the counted entries are zero or unknown.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    private static MainWindowViewModel SourceChoiceModel(
        string caseDirectory, ConfigDocument document, Func<int?>? entryCount = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return new MainWindowViewModel(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            document,
            llmEntryCount: entryCount);
    }

    private static ConfigDocument SavedSourceDocument(string directory)
    {
        ConfigStore.Save(TestSettings.Config(directory), directory);
        return new ConfigDocument(ConfigStore.Load(directory), directory);
    }

    [Fact]
    public void Offline_BookNLP_is_the_default_source()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-default");
        MainWindowViewModel model = SourceChoiceModel(directory, TestSettings.Document(directory), () => 2);

        Assert.Equal(AttributionSource.BookNlp, model.SelectedAttributionSource);
        Assert.True(model.IsBookNlpSelected);
        Assert.False(model.IsOnlineSelected);
    }

    [Fact]
    public void Qa_defaults_on_and_streaming_defaults_off()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-defaults");
        MainWindowViewModel model = SourceChoiceModel(directory, TestSettings.Document(directory), () => 2);

        Assert.True(model.OnlineQaEnabled);
        Assert.False(model.OnlineStreamingEnabled);
    }

    [Fact]
    public void Zero_entries_disable_online_with_a_reason_naming_the_missing_entries()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-zero");
        MainWindowViewModel model = SourceChoiceModel(directory, TestSettings.Document(directory), () => 0);

        Assert.Equal(0, model.LlmEntryCount);
        Assert.False(model.CanSelectOnline);
        Assert.True(model.HasOnlineUnavailableReason);
        Assert.Contains("no LLM entries", model.OnlineUnavailableReason, StringComparison.Ordinal);

        model.SelectedAttributionSource = AttributionSource.Online;

        Assert.Equal(AttributionSource.BookNlp, model.SelectedAttributionSource);
        Assert.True(model.IsBookNlpSelected);
    }

    [Fact]
    public void Unknown_count_disables_online_like_zero()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-unknown");
        MainWindowViewModel model = SourceChoiceModel(
            directory, TestSettings.Document(directory), () => (int?)null);

        Assert.Equal(0, model.LlmEntryCount);
        Assert.False(model.CanSelectOnline);
        Assert.Contains("no LLM entries", model.OnlineUnavailableReason, StringComparison.Ordinal);

        model.SelectedAttributionSource = AttributionSource.Online;

        Assert.Equal(AttributionSource.BookNlp, model.SelectedAttributionSource);
    }

    [Fact]
    public void Missing_provider_disables_online()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-no-provider");
        MainWindowViewModel model = SourceChoiceModel(directory, TestSettings.Document(directory));

        Assert.False(model.CanSelectOnline);
        Assert.Contains("no LLM entries", model.OnlineUnavailableReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Nonzero_entries_make_online_selectable()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-nonzero");
        MainWindowViewModel model = SourceChoiceModel(directory, TestSettings.Document(directory), () => 2);

        Assert.Equal(2, model.LlmEntryCount);
        Assert.True(model.CanSelectOnline);
        Assert.False(model.HasOnlineUnavailableReason);
        Assert.Equal("", model.OnlineUnavailableReason);

        model.SelectedAttributionSource = AttributionSource.Online;

        Assert.True(model.IsOnlineSelected);
        Assert.False(model.IsBookNlpSelected);

        model.SelectedAttributionSource = AttributionSource.BookNlp;

        Assert.True(model.IsBookNlpSelected);
        Assert.False(model.IsOnlineSelected);
    }

    [Fact]
    public void Qa_and_streaming_toggles_persist_through_the_configuration()
    {
        string directory = WorkPaths.NewCaseDirectory("analysis-source-persist");
        ConfigDocument document = SavedSourceDocument(directory);
        MainWindowViewModel model = SourceChoiceModel(directory, document, () => 1);

        model.OnlineQaEnabled = false;
        model.OnlineStreamingEnabled = true;

        AppConfig saved = ConfigStore.Load(directory);
        Assert.False(saved.OnlineQaEnabled);
        Assert.True(saved.OnlineStreamingEnabled);

        MainWindowViewModel restarted = SourceChoiceModel(
            directory, new ConfigDocument(ConfigStore.Load(directory), directory), () => 1);

        Assert.False(restarted.OnlineQaEnabled);
        Assert.True(restarted.OnlineStreamingEnabled);
    }

    [Fact]
    public async Task BookNLP_selection_runs_todays_analyze_path()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-source-booknlp");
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
            TestSettings.Document(workflow.DataRoot),
            llmEntryCount: () => 2)
        {
            PickEpubPath = () => epub,
        };

        Assert.Equal(AttributionSource.BookNlp, model.SelectedAttributionSource);

        await model.ImportAsync();
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        await model.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(AppScreen.Review, model.ActiveScreen);
    }
}
