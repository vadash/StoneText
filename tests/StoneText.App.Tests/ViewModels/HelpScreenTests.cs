using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Help screen at the ViewModel seam: the rail command that moves to it, the clean switch
/// between Help, Settings, and Book, and the log folder the page binds from the Activity dock.
/// </summary>
public sealed class HelpScreenTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static MainWindowViewModel Model(string caseName, out string dataRoot)
    {
        string directory = WorkPaths.NewCaseDirectory(caseName);
        dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        return TestViewModels.MainWindow(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: TestSettings.For(directory),
            player: new ScriptedPreviewPlayer(),
            document: TestSettings.Document(directory));
    }

    [Fact]
    public void Rail_moves_to_help_and_clears_the_settings_mark()
    {
        MainWindowViewModel model = Model("help-rail", out _);

        model.ShowHelpCommand.Execute(null);

        Assert.Equal(AppScreen.Help, model.ActiveScreen);
        Assert.True(model.IsHelpActive);
        Assert.False(model.IsSettingsActive);
        Assert.False(model.IsBookActive);
    }

    [Fact]
    public void Book_and_settings_stay_reachable_from_help_with_no_state_left_over()
    {
        MainWindowViewModel model = Model("help-switch", out _);

        model.ShowHelpCommand.Execute(null);
        model.ShowBookCommand.Execute(null);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.IsBookActive);
        Assert.False(model.IsHelpActive);

        model.ShowSettingsCommand.Execute(null);
        Assert.Equal(AppScreen.Settings, model.ActiveScreen);

        model.ShowHelpCommand.Execute(null);
        Assert.Equal(AppScreen.Help, model.ActiveScreen);
        Assert.True(model.IsHelpActive);
        Assert.False(model.IsSettingsActive);
    }

    [Fact]
    public void Help_page_names_the_log_folder_under_the_model_data_root()
    {
        MainWindowViewModel model = Model("help-log", out string dataRoot);

        Assert.Equal(Path.Combine(dataRoot, "logs"), model.Activity.LogFolderPath);
        Assert.EndsWith("logs", model.Activity.LogFolderPath);
    }
}
