using System.Windows.Threading;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Settings screen at the ViewModel seam: the rail entry, the nine rows seeded from the loaded
/// config, the six chain toggles defaulting on, the automatic CPU budget resolved through the same
/// launch plan the app uses, a commit that writes the validated document and names the restart, a
/// preview that invokes the processed path once with gap zero and no cache write, and every refusal
/// keeping the edits while the file stays untouched. A commit with no change writes nothing.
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
        SentenceGapMs: 200,
        ParagraphGapMs: 600,
        LogLevel: LogLevelSetting.Error,
        Voices: Array.Empty<VoicePreference>(),
        RememberedVoices: Array.Empty<RememberedVoice>(),
        LlmConcurrency: 4,
        ChapterGapMs: 5000);
    private static SettingsViewModel Settings(string directory) =>
        new(new ConfigDocument(Config(directory), directory), TestSettings.Topology);

    /// <summary>Writes the seeded document so a commit has the previous bytes to replace or keep.</summary>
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
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: Settings(directory),
            player: new ScriptedPreviewPlayer(),
            document: TestSettings.Document(directory));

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
    public void Nine_rows_seed_from_the_loaded_config()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-seed");
        AppConfig config = Config(directory) with
        {
            EdgeConcurrency = 3,
            PhononGpuRequests = 3,
            OmniVoiceGpuRequests = 1,
            ExportConcurrency = 5,
            SentenceGapMs = 0,
            ParagraphGapMs = 1000,
            ChapterGapMs = 3000,
            LlmConcurrency = 6,
        };

        var settings = new SettingsViewModel(
            new ConfigDocument(config, directory), TestSettings.Topology);

        Assert.Equal("3", settings.EdgeSockets);
        Assert.True(settings.IsCpuAuto);
        Assert.Equal("10", settings.CpuThreads);
        Assert.Equal(10, settings.CpuResolvedThreads);
        Assert.Equal("3", settings.PhononGpuRequests);
        Assert.Equal("1", settings.OmniVoiceGpuRequests);
        Assert.Equal("5", settings.ExportConcurrency);
        Assert.Equal("6", settings.LlmConcurrency);
        Assert.Equal("0", settings.SentenceGapMs);
        Assert.Equal("1000", settings.ParagraphGapMs);
        Assert.Equal("3000", settings.ChapterGapMs);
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
    public void Six_chain_toggles_seed_on_from_a_record_without_them()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-chain-seed");
        var settings = new SettingsViewModel(
            new ConfigDocument(Config(directory), directory), TestSettings.Topology);

        Assert.True(settings.EqualizerEnabled);
        Assert.True(settings.DeEsserEnabled);
        Assert.True(settings.CompressorEnabled);
        Assert.True(settings.SilenceRemovalEnabled);
        Assert.True(settings.NormalizeEnabled);
        Assert.True(settings.FadeInEnabled);
    }

    [Fact]
    public void Chain_toggle_commit_writes_the_file_and_states_the_restart_requirement()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-chain-commit");
        SettingsViewModel settings = SavedSettings(directory);
        settings.EqualizerEnabled = false;
        settings.CompressorEnabled = false;

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.False(saved.EqualizerEnabled);
        Assert.True(saved.DeEsserEnabled);
        Assert.False(saved.CompressorEnabled);
        Assert.True(saved.SilenceRemovalEnabled);
        Assert.True(saved.NormalizeEnabled);
        Assert.True(saved.FadeInEnabled);
    }

    [Fact]
    public void Preview_command_stays_disabled_until_a_runner_is_assigned()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-preview-gate"));

        Assert.False(settings.PreviewAudioProcessingCommand.CanExecute(null));

        settings.PreviewRunner = (_, _) => Task.CompletedTask;

        Assert.True(settings.PreviewAudioProcessingCommand.CanExecute(null));

        settings.PreviewRunner = null;

        Assert.False(settings.PreviewAudioProcessingCommand.CanExecute(null));
    }

    [Fact]
    public void Assigning_the_runner_refreshes_the_preview_command()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-preview-refresh"));
        int changed = 0;
        settings.PreviewAudioProcessingCommand.CanExecuteChanged += (_, _) => changed++;

        settings.PreviewRunner = (_, _) => Task.CompletedTask;
        // CommandManager posts the requery instead of raising it at once, so run the queue first.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Assert.Equal(1, changed);
        Assert.True(settings.PreviewAudioProcessingCommand.CanExecute(null));
    }

    [Fact]
    public async Task Preview_command_runs_the_processed_path_once_with_gap_zero_and_no_cache_write()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-preview-command");
        SettingsViewModel settings = SavedSettings(directory);
        int calls = 0;
        string? seenChain = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.PreviewRunner = (policy, process) =>
        {
            calls++;
            seenChain = StoneText.App.Conversion.AudioChainFilter.Build(policy, 0);
            entered.TrySetResult();
            return Task.CompletedTask;
        };

        Assert.True(settings.PreviewAudioProcessingCommand.CanExecute(null));
        settings.PreviewAudioProcessingCommand.Execute(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, calls);
        Assert.NotNull(seenChain);
        Assert.Contains("silenceremove", seenChain, StringComparison.Ordinal);
        Assert.Contains("stop_silence=0.3", seenChain, StringComparison.Ordinal);
        Assert.DoesNotContain("stop_silence=0.6", seenChain, StringComparison.Ordinal);
        string previewsRoot = Path.Combine(Path.GetFullPath(Path.Combine(directory, "data")), "previews");
        Assert.False(
            Directory.Exists(previewsRoot)
            && Directory.EnumerateFiles(previewsRoot, "*", SearchOption.AllDirectories)
                .Any(path => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Preview_invokes_the_processed_path_once_with_gap_zero_and_no_cache_write()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-chain-preview");
        SettingsViewModel settings = SavedSettings(directory);
        int calls = 0;
        string? seenChain = null;
        settings.PreviewRunner = (policy, process) =>
        {
            calls++;
            seenChain = StoneText.App.Conversion.AudioChainFilter.Build(policy, 0);
            return Task.CompletedTask;
        };

        await settings.PreviewAudioProcessingAsync();
        Assert.Equal(1, calls);
        Assert.NotNull(seenChain);
        Assert.Contains("silenceremove", seenChain, StringComparison.Ordinal);
        Assert.Contains("stop_silence=0.3", seenChain, StringComparison.Ordinal);
        Assert.DoesNotContain("stop_silence=0.6", seenChain, StringComparison.Ordinal);
        string previewsRoot = Path.Combine(Path.GetFullPath(Path.Combine(directory, "data")), "previews");
        Assert.False(
            Directory.Exists(previewsRoot)
                && Directory.EnumerateFiles(previewsRoot, "*", SearchOption.AllDirectories)
                    .Any(path => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
    }
    [Fact]
    public void Test_llm_command_stays_disabled_until_a_probe_runner_is_assigned()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-probe-gate"));

        Assert.False(settings.TestLlmCommand.CanExecute(null));

        settings.ProbeRunner = _ => Task.FromResult("LLM ok");

        Assert.True(settings.TestLlmCommand.CanExecute(null));

        settings.ProbeRunner = null;

        Assert.False(settings.TestLlmCommand.CanExecute(null));
    }

    [Fact]
    public async Task Test_llm_command_is_disabled_while_the_probe_runs_and_reenabled_after()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-probe-running"));
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string line = "LLM ok \u2014 1 ms \u2014 37 in / 24 out \u2014 private/rewritten-model";
        settings.ProbeRunner = _ => gate.Task;

        Task probe = settings.TestLlmAsync();

        Assert.False(settings.TestLlmCommand.CanExecute(null));

        gate.SetResult(line);
        await probe;

        Assert.True(settings.TestLlmCommand.CanExecute(null));
        Assert.Equal(line, settings.StatusText);
    }

    [Fact]
    public async Task Test_llm_failure_lands_verbatim_and_raises_the_failure_event()
    {
        SettingsViewModel settings = Settings(WorkPaths.NewCaseDirectory("settings-probe-failure"));
        string? recorded = null;
        settings.FailureRecorded += message => recorded = message;
        settings.ProbeRunner = _ => Task.FromException<string>(
            new InvalidOperationException("LLM probe failed: no access"));

        await settings.TestLlmAsync();

        Assert.Equal("LLM probe failed: no access", settings.StatusText);
        Assert.Equal("LLM probe failed: no access", recorded);
        Assert.True(settings.TestLlmCommand.CanExecute(null));
    }

    [Fact]
    public void Commit_writes_all_nine_values_and_states_the_restart_requirement()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-commit");
        SettingsViewModel settings = SavedSettings(directory);
        settings.EdgeSockets = "5";
        settings.IsCpuAuto = false;
        settings.CpuThreads = "6";
        settings.PhononGpuRequests = "3";
        settings.OmniVoiceGpuRequests = "1";
        settings.ExportConcurrency = "5";
        settings.LlmConcurrency = "6";
        settings.SentenceGapMs = "0";
        settings.ParagraphGapMs = "1000";
        settings.ChapterGapMs = "3000";

        settings.Commit();

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(5, saved.EdgeConcurrency);
        Assert.Equal(6, saved.PhononCpuThreads);
        Assert.Equal(3, saved.PhononGpuRequests);
        Assert.Equal(1, saved.OmniVoiceGpuRequests);
        Assert.Equal(5, saved.ExportConcurrency);
        Assert.Equal(6, saved.LlmConcurrency);
        Assert.Equal(0, saved.SentenceGapMs);
        Assert.Equal(1000, saved.ParagraphGapMs);
        Assert.Equal(3000, saved.ChapterGapMs);
        Assert.Equal(Config(directory).DataRoot, saved.DataRoot);
        Assert.Equal(Config(directory).PhononDevice, saved.PhononDevice);
        Assert.Equal(48_000, saved.ExportBitrateBps);
        Assert.Equal(7, saved.ExportCompressionLevel);
        Assert.Equal(LogLevelSetting.Error, saved.LogLevel);
    }

    [Fact]
    public void A_failed_commit_keeps_the_file_and_the_edits_and_shows_the_reason()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-commit-io");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.EdgeSockets = "5";

        using (new FileStream(ConfigPath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.Commit();

            Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("5", settings.EdgeSockets);
    }

    [Fact]
    public void A_failed_commit_is_one_error_row_in_the_dock_naming_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-bottom-status");
        SettingsViewModel settings = SavedSettings(directory);
        string dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        var model = new MainWindowViewModel(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: settings,
            player: new ScriptedPreviewPlayer(),
            document: TestSettings.Document(directory));
        settings.EdgeSockets = "5";

        using (new FileStream(ConfigPath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.Commit();

            Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
            ActivityLineViewModel row = Assert.Single(model.Activity.Lines, line => line.IsEntry);
            Assert.True(row.IsError);
            Assert.Contains(ConfigPath(directory), row.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_out_of_range_width_is_refused_by_the_store_message_with_the_file_untouched()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-range");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.EdgeSockets = "17";

        settings.Commit();

        Assert.Contains("edge.concurrency must be an integer between 1 and 16", settings.StatusText, StringComparison.Ordinal);
        Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("17", settings.EdgeSockets);
    }
    [Theory]
    [InlineData("0")]
    [InlineData("9")]
    public void An_out_of_range_llm_concurrency_is_refused_by_the_store_message_with_the_file_untouched(string value)
    {
        string directory = WorkPaths.NewCaseDirectory("settings-llm-range");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.LlmConcurrency = value;

        settings.Commit();

        Assert.Contains("llm.concurrency must be an integer between 1 and 8", settings.StatusText, StringComparison.Ordinal);
        Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal(value, settings.LlmConcurrency);
    }

    [Fact]
    public void A_non_integer_llm_concurrency_is_refused_without_touching_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-llm-non-integer");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.LlmConcurrency = "two";

        settings.Commit();

        Assert.Contains("LLM concurrency must be a whole number", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("two", settings.LlmConcurrency);
    }


    [Fact]
    public void A_manual_cpu_budget_above_the_automatic_maximum_keeps_the_last_value_that_passed()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-cpu-max");
        SettingsViewModel settings = SavedSettings(directory);
        settings.IsCpuAuto = false;
        Assert.Equal(10, ConfigStore.Load(directory).PhononCpuThreads);
        byte[] afterToggle = File.ReadAllBytes(ConfigPath(directory));
        settings.CpuThreads = "12";

        settings.Commit();

        Assert.Contains("automatic maximum of 10", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(afterToggle, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal(10, ConfigStore.Load(directory).PhononCpuThreads);
        Assert.Equal("12", settings.CpuThreads);
    }

    [Fact]
    public void A_non_integer_field_is_refused_without_touching_the_file()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-non-integer");
        SettingsViewModel settings = SavedSettings(directory);
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.PhononGpuRequests = "two";

        settings.Commit();

        Assert.Contains("Phonon GPU requests must be a whole number", settings.StatusText, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("two", settings.PhononGpuRequests);
    }

    [Fact]
    public void A_commit_with_no_change_writes_nothing_and_leaves_the_line_empty()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-unchanged");
        SettingsViewModel settings = SavedSettings(directory);
        string path = ConfigPath(directory);
        File.SetLastWriteTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime written = File.GetLastWriteTimeUtc(path);
        byte[] before = File.ReadAllBytes(path);

        settings.Commit();

        Assert.Equal("", settings.StatusText);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void A_commit_after_a_saved_change_compares_against_the_running_document()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-running-document");
        SettingsViewModel settings = SavedSettings(directory);
        settings.EdgeSockets = "5";
        settings.Commit();
        string path = ConfigPath(directory);
        DateTime written = File.GetLastWriteTimeUtc(path);
        byte[] saved = File.ReadAllBytes(path);

        settings.Commit();

        Assert.Equal("", settings.StatusText);
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Import_applies_known_fields_keeps_the_data_root_and_reseeds_every_field()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-import");
        SettingsViewModel settings = SavedSettings(directory);
        string importPath = Path.Combine(directory, "imported-config.json");
        File.WriteAllText(importPath, ImportDocument(schemaVersion: 3));
        settings.PickConfigImportPath = () => importPath;

        settings.ImportConfigCommand.Execute(null);

        Assert.Equal(
            "Imported 12 values, kept 16, ignored 3. Saved. Restart StoneText to apply the new values.",
            settings.StatusText);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(7, saved.EdgeConcurrency);
        Assert.Equal(3, saved.PhononCpuThreads);
        Assert.Equal(3, saved.PhononGpuRequests);
        Assert.Equal(PhononDevice.Cuda, saved.PhononDevice);
        Assert.Equal(1, saved.OmniVoiceGpuRequests);
        Assert.Equal(5, saved.ExportConcurrency);
        Assert.Equal(2, saved.LlmConcurrency);
        Assert.Equal(96_000, saved.ExportBitrateBps);
        Assert.Equal(3, saved.ExportCompressionLevel);
        Assert.Equal(LogLevelSetting.Debug, saved.LogLevel);
        Assert.Equal(Config(directory).DataRoot, saved.DataRoot);
        VoicePreference voice = Assert.Single(saved.Voices);
        Assert.Equal(new VoicePreference("edge", "en-US-AvaNeural", true, "narration"), voice);
        Assert.Equal("7", settings.EdgeSockets);
        Assert.False(settings.IsCpuAuto);
        Assert.Equal("3", settings.CpuThreads);
        Assert.Equal("3", settings.PhononGpuRequests);
        Assert.Equal("5", settings.ExportConcurrency);
        Assert.Equal("2", settings.LlmConcurrency);
        Assert.Equal("5000", settings.ChapterGapMs);
    }

    [Fact]
    public void A_field_commit_after_an_import_writes_back_the_imported_values_not_the_stale_text()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-import-commit");
        SettingsViewModel settings = SavedSettings(directory);
        string importPath = Path.Combine(directory, "imported-config.json");
        File.WriteAllText(importPath, ImportDocument(schemaVersion: 5));
        settings.PickConfigImportPath = () => importPath;
        settings.ImportConfigCommand.Execute(null);

        settings.PhononGpuRequests = "4";
        settings.Commit();

        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(4, saved.PhononGpuRequests);
        Assert.Equal(7, saved.EdgeConcurrency);
        Assert.Equal(3, saved.PhononCpuThreads);
        Assert.Equal(PhononDevice.Cuda, saved.PhononDevice);
        Assert.Equal(LogLevelSetting.Debug, saved.LogLevel);
        Assert.Single(saved.Voices);
        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
    }

    [Fact]
    public void Export_writes_a_schema_8_document_with_an_empty_data_root()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-export");
        SettingsViewModel settings = SavedSettings(directory);
        string exportPath = Path.Combine(directory, "stonetext-config.json");
        settings.PickConfigExportPath = () => exportPath;

        settings.ExportConfigCommand.Execute(null);

        Assert.Equal($"Exported the configuration to {exportPath}.", settings.StatusText);
        string text = File.ReadAllText(exportPath);
        Assert.Contains("\"schema_version\": 8", text, StringComparison.Ordinal);
        Assert.Contains("\"data_root\": \"\"", text, StringComparison.Ordinal);

        string reloadDirectory = WorkPaths.NewCaseDirectory("settings-export-reload");
        File.Copy(exportPath, Path.Combine(reloadDirectory, "config.json"));
        AppConfig reloaded = ConfigStore.Load(reloadDirectory);
        Assert.Equal(Path.Combine(reloadDirectory, "data"), reloaded.DataRoot);
        Assert.Equal(2, reloaded.EdgeConcurrency);
    }

    [Fact]
    public void A_failed_import_names_the_picked_file_in_one_error_row()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-import-failure");
        SettingsViewModel settings = SavedSettings(directory);
        string importPath = Path.Combine(directory, "broken.json");
        File.WriteAllText(importPath, "{ not json");
        settings.PickConfigImportPath = () => importPath;
        string dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        var model = new MainWindowViewModel(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: settings,
            player: new ScriptedPreviewPlayer(),
            document: TestSettings.Document(directory));

        settings.ImportConfigCommand.Execute(null);

        Assert.Contains(importPath, settings.StatusText, StringComparison.Ordinal);
        ActivityLineViewModel row = Assert.Single(model.Activity.Lines, line => line.IsEntry);
        Assert.True(row.IsError);
        Assert.Contains(importPath, row.Message, StringComparison.Ordinal);
    }

    private static string ImportDocument(int schemaVersion) => $$"""
        {
          "schema_version": {{schemaVersion}},
          "data_root": "D:/another-install",
          "edge": { "concurrency": 7 },
          "phonon": { "device": "cuda", "cpu_threads": 3, "gpu_requests": 3 },
          "omnivoice": { "gpu_requests": 1 },
          "export": { "concurrency": 5, "bitrate_bps": 96000, "compression_level": 3 },
          "llm": { "concurrency": 2 },
          "log": { "level": "debug" },
          "unknown_key": true,
          "voices": [
            { "provider": "edge", "voice_id": "en-US-AvaNeural", "banned": true, "note": "narration" }
          ],
          "remembered_voices": [
            { "role": "narrator", "provider": "edge", "voice_id": "en-US-AvaNeural" }
          ]
        }
        """;
}
