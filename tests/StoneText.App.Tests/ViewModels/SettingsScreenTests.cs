using System.Text.Json;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Settings screen at the ViewModel seam: fifteen numeric drafts, including the five STT
/// fields, commit through the validated document; unchanged drafts do not write, and refusals keep
/// edits and bytes without claiming a restart. Automatic CPU and chain toggles commit immediately,
/// preview and LLM commands gate on their injected runners, and import reseeds every field so a
/// later commit preserves imported values. Export proves picked-path wiring; ConfigExchangeTests
/// owns exhaustive file semantics.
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
        ChapterGapMs: 5000,
        RoleSwitchGapMs: 240);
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
    public void Commit_writes_every_numeric_draft_field_and_states_the_restart_requirement()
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
        settings.RoleSwitchGapMs = "180";
        settings.SttBatchSize = "8";
        settings.SpeakerPauseSplitMs = "1250";
        settings.TopSpeakers = "9";
        settings.MinClipsPerSpeaker = "7";
        settings.MaxClipsPerSpeaker = "120";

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
        Assert.Equal(180, saved.RoleSwitchGapMs);
        Assert.Equal(8, saved.SttBatchSize);
        Assert.Equal(1250, saved.SpeakerPauseSplitMs);
        Assert.Equal(9, saved.TopSpeakers);
        Assert.Equal(7, saved.MinClipsPerSpeaker);
        Assert.Equal(120, saved.MaxClipsPerSpeaker);
        Assert.Equal(Config(directory).DataRoot, saved.DataRoot);
        Assert.Equal(Config(directory).PhononDevice, saved.PhononDevice);
        Assert.Equal(48_000, saved.ExportBitrateBps);
        Assert.Equal(7, saved.ExportCompressionLevel);
        Assert.Equal(LogLevelSetting.Error, saved.LogLevel);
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
    public void A_failed_commit_keeps_the_file_and_edits_and_reports_one_error_row()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-commit-io");
        SettingsViewModel settings = SavedSettings(directory);
        string dataRoot = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataRoot);
        var model = TestViewModels.MainWindow(
            BookWorkflowFixture.Open(dataRoot),
            TtsProviderRegistry.Empty,
            MarshalInline,
            settings: settings,
            player: new ScriptedPreviewPlayer(),
            document: TestSettings.Document(directory));
        byte[] before = File.ReadAllBytes(ConfigPath(directory));
        settings.EdgeSockets = "5";

        using (new FileStream(ConfigPath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.Commit();

            Assert.Contains(ConfigPath(directory), settings.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
            ActivityLineViewModel row = Assert.Single(
                model.Activity.Lines, line => line.IsEntry && line.IsError);
            Assert.Contains(ConfigPath(directory), row.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal("5", settings.EdgeSockets);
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
        Assert.DoesNotContain("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(afterToggle, File.ReadAllBytes(ConfigPath(directory)));
        Assert.Equal(10, ConfigStore.Load(directory).PhononCpuThreads);
        Assert.Equal("12", settings.CpuThreads);
    }

    [Fact]
    public async Task Preview_command_requires_a_runner_then_invokes_it_once_without_a_cache_write()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-preview-command");
        SettingsViewModel settings = SavedSettings(directory);
        int calls = 0;
        StoneText.App.Conversion.OutputPolicy? seenPolicy = null;
        string? seenSource = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.False(settings.PreviewAudioProcessingCommand.CanExecute(null));

        settings.PreviewRunner = (policy, process) =>
        {
            calls++;
            seenPolicy = policy;
            seenSource = process("source", "chain");
            entered.TrySetResult();
            return Task.CompletedTask;
        };

        Assert.True(settings.PreviewAudioProcessingCommand.CanExecute(null));
        settings.PreviewAudioProcessingCommand.Execute(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, calls);
        Assert.NotNull(seenPolicy);
        Assert.Equal(200, seenPolicy.SentenceGapMs);
        Assert.Equal(600, seenPolicy.ParagraphGapMs);
        Assert.Equal(240, seenPolicy.RoleSwitchGapMs);
        Assert.True(seenPolicy.SilenceRemovalEnabled);
        Assert.Equal("source", seenSource);
        string previewsRoot = Path.Combine(Path.GetFullPath(Path.Combine(directory, "data")), "previews");
        Assert.False(
            Directory.Exists(previewsRoot)
            && Directory.EnumerateFiles(previewsRoot, "*", SearchOption.AllDirectories)
                .Any(path => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));

        settings.PreviewRunner = null;

        Assert.False(settings.PreviewAudioProcessingCommand.CanExecute(null));
    }

    [Fact]
    public async Task Test_llm_command_gates_each_probe_and_reports_success_and_failure()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-probe");
        SettingsViewModel settings = Settings(directory);
        string? recorded = null;
        settings.FailureRecorded += message => recorded = message;
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.False(settings.TestLlmCommand.CanExecute(null));

        settings.ProbeRunner = _ => gate.Task;

        Assert.True(settings.TestLlmCommand.CanExecute(null));
        Task probe = settings.TestLlmAsync();

        Assert.False(settings.TestLlmCommand.CanExecute(null));

        gate.SetResult("LLM ok \u2014 1 ms \u2014 37 in / 24 out \u2014 private/rewritten-model");
        await probe;

        Assert.Contains("LLM ok", settings.StatusText, StringComparison.Ordinal);
        Assert.True(settings.TestLlmCommand.CanExecute(null));

        settings.ProbeRunner = _ => Task.FromException<string>(
            new InvalidOperationException("LLM probe failed: no access"));

        await settings.TestLlmAsync();

        Assert.Contains("no access", settings.StatusText, StringComparison.Ordinal);
        Assert.NotNull(recorded);
        Assert.Equal(settings.StatusText, recorded);
        Assert.True(settings.TestLlmCommand.CanExecute(null));
    }

    [Fact]
    public void Import_reseeds_and_survives_a_later_commit_and_export_uses_the_picked_path()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-import-export");
        SettingsViewModel settings = SavedSettings(directory);
        string importPath = Path.Combine(directory, "imported-config.json");
        File.WriteAllText(importPath, ImportDocument());
        string? pickedImportPath = null;
        settings.PickConfigImportPath = () => pickedImportPath = importPath;

        settings.ImportConfigCommand.Execute(null);

        Assert.Equal(importPath, pickedImportPath);
        Assert.Contains("Imported", settings.StatusText, StringComparison.Ordinal);
        Assert.Contains("Saved", settings.StatusText, StringComparison.Ordinal);
        Assert.Contains("restart", settings.StatusText, StringComparison.OrdinalIgnoreCase);
        AppConfig imported = ConfigStore.Load(directory);
        Assert.Equal(7, imported.EdgeConcurrency);
        Assert.Equal(3, imported.PhononCpuThreads);
        Assert.Equal(PhononDevice.Cuda, imported.PhononDevice);
        Assert.Equal(2, imported.LlmConcurrency);
        Assert.Equal(6, imported.SttBatchSize);
        Assert.Equal(220, imported.RoleSwitchGapMs);
        Assert.Equal(Config(directory).DataRoot, imported.DataRoot);
        VoicePreference voice = Assert.Single(imported.Voices);
        Assert.Equal(new VoicePreference("edge", "en-US-AvaNeural", true, "narration"), voice);
        Assert.Equal("7", settings.EdgeSockets);
        Assert.False(settings.IsCpuAuto);
        Assert.Equal("3", settings.CpuThreads);
        Assert.Equal("2", settings.LlmConcurrency);
        Assert.Equal("6", settings.SttBatchSize);
        Assert.Equal("220", settings.RoleSwitchGapMs);

        settings.PhononGpuRequests = "4";
        settings.Commit();

        AppConfig saved = ConfigStore.Load(directory);
        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        Assert.Equal(4, saved.PhononGpuRequests);
        Assert.Equal(7, saved.EdgeConcurrency);
        Assert.Equal(3, saved.PhononCpuThreads);
        Assert.Equal(PhononDevice.Cuda, saved.PhononDevice);
        Assert.Equal(LogLevelSetting.Debug, saved.LogLevel);
        Assert.Equal(6, saved.SttBatchSize);
        Assert.Equal(220, saved.RoleSwitchGapMs);
        Assert.Single(saved.Voices);

        string exportPath = Path.Combine(directory, "stonetext-config.json");
        string? pickedExportPath = null;
        settings.PickConfigExportPath = () => pickedExportPath = exportPath;

        settings.ExportConfigCommand.Execute(null);

        Assert.Equal(exportPath, pickedExportPath);
        Assert.True(File.Exists(exportPath));
        using JsonDocument exported = JsonDocument.Parse(File.ReadAllText(exportPath));
        Assert.Equal("", exported.RootElement.GetProperty("data_root").GetString());
        Assert.Contains(exportPath, settings.StatusText, StringComparison.Ordinal);
        Assert.Contains("export", settings.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Chain_toggle_commit_writes_the_file_and_states_the_restart_requirement()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-chain-commit");
        SettingsViewModel settings = SavedSettings(directory);
        settings.EqualizerEnabled = false;

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        Assert.False(ConfigStore.Load(directory).EqualizerEnabled);

        settings.CompressorEnabled = false;

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        AppConfig saved = ConfigStore.Load(directory);
        Assert.False(saved.EqualizerEnabled);
        Assert.False(saved.CompressorEnabled);
    }

    [Fact]
    public void Export_container_choice_commits_at_once_and_seeds_from_the_document()
    {
        string directory = WorkPaths.NewCaseDirectory("settings-container-commit");
        SettingsViewModel settings = SavedSettings(directory);
        Assert.Equal("ogg_opus", settings.ExportContainer);
        Assert.Equal(["ogg_opus", "m4b_aac"], settings.ExportContainers.ToArray());

        settings.ExportContainer = "m4b_aac";

        Assert.Equal(SettingsViewModel.RestartRequirement, settings.StatusText);
        Assert.Equal("m4b_aac", ConfigStore.Load(directory).ExportContainer);
        var reseeded = new SettingsViewModel(
            new ConfigDocument(ConfigStore.Load(directory), directory), TestSettings.Topology);
        Assert.Equal("m4b_aac", reseeded.ExportContainer);
    }

    private static string ImportDocument() => """
        {
          "schema_version": 3,
          "data_root": "D:/another-install",
          "edge": { "concurrency": 7 },
          "phonon": { "device": "cuda", "cpu_threads": 3, "gpu_requests": 3 },
          "omnivoice": { "gpu_requests": 1 },
          "export": {
            "concurrency": 5,
            "bitrate_bps": 96000,
            "compression_level": 3,
            "sentence_gap_ms": 0,
            "paragraph_gap_ms": 1000,
            "chapter_gap_ms": 3000,
            "role_switch_gap_ms": 220
          },
          "llm": { "concurrency": 2 },
          "log": { "level": "debug" },
          "unknown_key": true,
          "voices": [
            { "provider": "edge", "voice_id": "en-US-AvaNeural", "banned": true, "note": "narration" }
          ],
          "remembered_voices": [
            { "role": "narrator", "provider": "edge", "voice_id": "en-US-AvaNeural" }
          ],
          "stt": {
            "batch_size": 6,
            "pause_split_ms": 1200,
            "top_speakers": 8,
            "min_clips_per_speaker": 6,
            "max_clips_per_speaker": 100
          }
        }
        """;
}
