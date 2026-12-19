using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Settings screen's pronunciation lexicon section: it shows the global file path and loaded
/// entry count, reloads the file through its command, reports invalid files on the status line,
/// and opens the lexicon folder through the injected shell action.
/// </summary>
public sealed class SettingsPronunciationTests
{
    private static SettingsViewModel Settings(string directory) =>
        new(new ConfigDocument(TestSettings.Config(directory), directory), TestSettings.Topology);

    private static string DataRoot(string directory)
    {
        string dataRoot = TestSettings.Config(directory).DataRoot;
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    [Fact]
    public void Settings_seeds_the_lexicon_path_and_count_and_reloads_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-pronunciation");
        string dataRoot = DataRoot(directory);
        File.WriteAllText(
            PronunciationLexicon.GlobalPath(dataRoot),
            """
            [
              { "pattern": "Tian", "replacement": "Tee" },
              { "pattern": "Zihao", "replacement": "Zee-how" }
            ]
            """);

        SettingsViewModel settings = Settings(directory);

        Assert.Equal(PronunciationLexicon.GlobalPath(dataRoot), settings.PronunciationPath);
        Assert.Equal(2, settings.PronunciationEntryCount);
        Assert.Contains("2", settings.PronunciationStatusText, StringComparison.Ordinal);

        File.WriteAllText(
            PronunciationLexicon.GlobalPath(dataRoot),
            """[{ "pattern": "Tian", "replacement": "Tee" }]""");
        settings.ReloadPronunciationCommand.Execute(null);

        Assert.Equal(1, settings.PronunciationEntryCount);
        Assert.Contains("1", settings.PronunciationStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void Reload_reports_an_invalid_regex_on_the_status_line()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-pronunciation-invalid");
        string dataRoot = DataRoot(directory);
        File.WriteAllText(
            PronunciationLexicon.GlobalPath(dataRoot),
            """[{ "pattern": "[unclosed", "replacement": "x", "regex": true }]""");

        SettingsViewModel settings = Settings(directory);

        Assert.Equal(0, settings.PronunciationEntryCount);
        Assert.Contains("regex", settings.PronunciationStatusText, StringComparison.OrdinalIgnoreCase);

        settings.ReloadPronunciationCommand.Execute(null);

        Assert.Contains("regex", settings.PronunciationStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("regex", settings.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Open_folder_command_uses_the_injected_shell_action()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-pronunciation-open");
        string dataRoot = DataRoot(directory);
        SettingsViewModel settings = Settings(directory);
        string? opened = null;
        settings.OpenFolder = path =>
        {
            opened = path;
            return true;
        };

        Assert.True(settings.OpenPronunciationFolderCommand.CanExecute(null));
        settings.OpenPronunciationFolderCommand.Execute(null);

        Assert.Equal(dataRoot, opened);
    }

    [Fact]
    public void Open_folder_command_reports_a_non_io_exception_on_the_status_line()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-pronunciation-open-failure");
        DataRoot(directory);
        SettingsViewModel settings = Settings(directory);
        string? failure = null;
        settings.FailureRecorded += message => failure = message;
        settings.OpenFolder = _ => throw new InvalidOperationException("Shell refused.");

        settings.OpenPronunciationFolderCommand.Execute(null);

        Assert.Contains("could not be opened", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(settings.StatusText, failure);
    }
}
