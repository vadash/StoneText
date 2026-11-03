using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Settings screen at the ViewModel seam: the rail entry, the five rows seeded from the loaded
/// config, the automatic CPU budget resolved through the same launch plan the app uses, a save
/// that writes the validated document and names the restart, and every refusal keeping the edits
/// while the file stays untouched.
/// </summary>
public sealed class SettingsScreenTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static AppConfig Config(string directory) => new(
        Path.Combine(directory, "data"),
        EdgeConcurrency: 2,
        PhononCpuThreads: -1,
        PhononGpuRequests: 2,
        PhononDevice.Cpu,
        OmniVoiceGpuRequests: 2,
        ExportConcurrency: 4,
        ExportBitrateBps: 48_000,
        ExportCompressionLevel: 7,
        LogLevelSetting.Error);

    private static SettingsViewModel Settings(string directory) =>
        new(Config(directory), directory, TestSettings.Topology);

    /// <summary>Writes the seeded document so a save has the previous bytes to replace or keep.</summary>
    private static SettingsViewModel SavedSettings(string directory)
    {
        ConfigStore.Save(Config(directory), directory);
        return Settings(directory);
    }

    private static string ConfigPath(string directory) => Path.Combine(directory, "config.json");

    [Fact]
    public void Rail_moves_to_settings_and_back_like_the_other_entries()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-rail");
        string dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        var model = new MainWindowViewModel(
            new BookWorkflow(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: Settings(directory));

        model.ShowSettingsCommand.Execute(null);

        Assert.Equal(AppScreen.Settings, model.ActiveScreen);
        Assert.True(model.IsSettingsActive);
        Assert.False(model.IsBookActive);
        Assert.False(model.IsReviewActive);
        Assert.False(model.IsCastingActive);
        Assert.False(model.IsConversionActive);

        model.ShowBookCommand.Execute(null);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.IsBookActive);
        Assert.False(model.IsSettingsActive);
    }

    [Fact]
    public void Five_rows_seed_from_the_loaded_config()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-seed");
        AppConfig config = Config(directory) with
        {
            EdgeConcurrency = 3,
            PhononGpuRequests = 3,
            OmniVoiceGpuRequests = 1,
            ExportConcurrency = 5,
        };

        var settings = new SettingsViewModel(config, directory, TestSettings.Topology);

        Assert.Equal("3", settings.EdgeSockets);
        Assert.True(settings.IsCpuAuto);
        Assert.Equal("10", settings.CpuThreads);
        Assert.Equal(10, settings.CpuResolvedThreads);
        Assert.Equal("3", settings.PhononGpuRequests);
        Assert.Equal("1", settings.OmniVoiceGpuRequests);
        Assert.Equal("5", settings.ExportConcurrency);
        Assert.Equal("", settings.StatusText);
    }

    [Fact]
    public void Automatic_cpu_uses_the_plan_thread_count_and_a_lower_manual_value_floors_to_whole_cores()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-auto"));

        Assert.True(settings.IsCpuAuto);
        Assert.Equal(10, settings.CpuResolvedThreads);
        Assert.Equal(10, settings.CpuPlanThreads);

        settings.IsCpuAuto = false;
        settings.CpuThreads = "3";

        Assert.Equal(2, settings.CpuPlanThreads);
        Assert.Equal(10, settings.CpuResolvedThreads);
        Assert.Contains("resolves to 10 threads", settings.CpuPlanText, StringComparison.Ordinal);
        Assert.Contains("plan uses 2 threads", settings.CpuPlanText, StringComparison.Ordinal);

        settings.CpuThreads = "4";

        Assert.Equal(4, settings.CpuPlanThreads);
    }

    [Fact]
    public void Save_writes_the_file_and_states_the_restart_requirement()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-save");
        SettingsViewModel settings = SavedSettings(directory);
        settings.EdgeSockets = "5";
        settings.OmniVoiceGpuRequests = "1";

        settings.SaveCommand.Execute(null);

        Assert.Contains("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(5, saved.EdgeConcurrency);
        Assert.Equal(1, saved.OmniVoiceGpuRequests);
        Assert.Equal(Config(directory).DataRoot, saved.DataRoot);
        Assert.Equal(Config(directory).PhononDevice, saved.PhononDevice);
        Assert.Equal(48_000, saved.ExportBitrateBps);
        Assert.Equal(7, saved.ExportCompressionLevel);
    }

    [Fact]
    public void A_failed_write_keeps_the_file_and_the_edits_and_shows_the_reason()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-save-io");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.EdgeSockets = "5";

        using (new FileStream(ConfigPath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.SaveCommand.Execute(null);

            Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("5", settings.EdgeSockets);
    }

    [Fact]
    public void A_failed_save_reaches_the_bottom_status_and_names_the_settings_screen()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-bottom-status");
        SettingsViewModel settings = SavedSettings(directory);
        string dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        var model = new MainWindowViewModel(
            new BookWorkflow(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: settings);
        settings.EdgeSockets = "5";

        using (new FileStream(ConfigPath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.SaveCommand.Execute(null);

            Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
            Assert.Contains("Latest failure on Settings:", model.BottomStatusText, StringComparison.Ordinal);
            Assert.Contains(ConfigPath(directory), model.BottomStatusText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_out_of_range_width_is_refused_by_the_store_message_with_the_file_untouched()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-range");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.EdgeSockets = "17";

        settings.SaveCommand.Execute(null);

        Assert.Contains("edge.concurrency must be an integer between 1 and 16", settings.StatusText, StringComparison.Ordinal);
        Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("17", settings.EdgeSockets);
    }

    [Fact]
    public void A_manual_cpu_budget_above_the_automatic_maximum_is_refused_by_the_maximum()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-cpu-max");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.IsCpuAuto = false;
        settings.CpuThreads = "12";

        settings.SaveCommand.Execute(null);

        Assert.Contains("automatic maximum of 10", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("12", settings.CpuThreads);
    }

    [Fact]
    public void A_non_integer_field_is_refused_without_touching_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-non-integer");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.PhononGpuRequests = "two";

        settings.SaveCommand.Execute(null);

        Assert.Contains("Phonon GPU requests must be a whole number", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("two", settings.PhononGpuRequests);
    }
}
