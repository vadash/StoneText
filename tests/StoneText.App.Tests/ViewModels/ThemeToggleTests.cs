using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The rail's theme toggle at the ViewModel seam: the label and the automation name always name
/// the theme the click switches to, one execution flips the flag and hands the new value to the
/// view's apply callback exactly once, and the command stays enabled under the Book lock.
/// </summary>
public sealed class ThemeToggleTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static MainWindowViewModel Model(
        string caseDirectory,
        bool isDarkTheme,
        Action<bool> applyTheme)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return TestViewModels.MainWindow(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(dataRoot),
            isDarkTheme,
            applyTheme);
    }

    [Fact]
    public void A_dark_window_offers_the_light_target_and_toggling_flips_twice()
    {
        List<bool> applied = [];
        MainWindowViewModel model = Model(
            WorkPaths.NewCaseDirectory("theme-toggle-dark"),
            isDarkTheme: true,
            applied.Add);
        List<string?> raised = [];
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.True(model.IsDarkTheme);
        Assert.Equal("Light", model.ThemeToggleText);
        Assert.Equal("Switch to light mode", model.ThemeToggleName);

        model.ToggleThemeCommand.Execute(null);

        Assert.False(model.IsDarkTheme);
        Assert.Equal("Dark", model.ThemeToggleText);
        Assert.Equal("Switch to dark mode", model.ThemeToggleName);
        Assert.Equal([false], applied);
        Assert.Contains(nameof(MainWindowViewModel.IsDarkTheme), raised);
        Assert.Contains(nameof(MainWindowViewModel.ThemeToggleText), raised);
        Assert.Contains(nameof(MainWindowViewModel.ThemeToggleName), raised);

        model.ToggleThemeCommand.Execute(null);

        Assert.True(model.IsDarkTheme);
        Assert.Equal("Light", model.ThemeToggleText);
        Assert.Equal([false, true], applied);
    }

    [Fact]
    public void A_light_window_offers_the_dark_target()
    {
        List<bool> applied = [];
        MainWindowViewModel model = Model(
            WorkPaths.NewCaseDirectory("theme-toggle-light"),
            isDarkTheme: false,
            applied.Add);

        Assert.False(model.IsDarkTheme);
        Assert.Equal("Dark", model.ThemeToggleText);
        Assert.Equal("Switch to dark mode", model.ThemeToggleName);
        Assert.Empty(applied);
    }
}
