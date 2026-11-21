using Serilog.Events;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Logging;

/// <summary>
/// The voice review batch and save lifecycle plus the configuration writes in the log: one
/// Information batch start and completion, full paths and per-file detail at Debug, one save
/// start and completion, a typed save refusal at Warning and an unexpected save failure at Error,
/// and one configuration write line with the path and the changed top-level fields.
/// </summary>
public sealed class VoiceSettingsLoggingTests
{
    private static List<SttProtocol.SttWord> Words(int clips, string speaker = "S", double offset = 0) =>
        Enumerable.Range(0, clips)
            .Select(i => new SttProtocol.SttWord($"clip{i}.", offset + i * 7.0, offset + i * 7.0 + 6.0, speaker))
            .ToList();

    private static VoicePackingSettings OneClipFloor() => new(800, 5, 1, 50);

    private static VoiceViewModel Model(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null) =>
        new(
            transcribe ?? ((_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3))),
            new SilentPlayer(),
            save,
            merge,
            OneClipFloor());

    private static string Message(LogEvent logEvent) => logEvent.RenderMessage();

    private sealed class SilentPlayer : IPreviewPlayer
    {
        public event Action<string>? OpenFailed { add { } remove { } }

        public event Action<string, string>? DecodeFailed { add { } remove { } }

        public event Action? PlaybackFinished { add { } remove { } }

        public void Open(string path)
        {
        }

        public void Open(string path, double startSeconds, double durationSeconds)
        {
        }

        public void Open(string path, IReadOnlyList<PreviewSpan> spans)
        {
        }

        public void Play()
        {
        }

        public void Close()
        {
        }
    }

    [Fact]
    public async Task Accepting_three_files_logs_one_batch_start_and_completion_with_paths_at_debug()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-batch-logging");
        string merged = Path.Combine(directory, "merged.wav");
        File.WriteAllBytes(merged, [0]);
        string[] names = ["voice one.mp3", "voice two.mp3", "voice three.mp3"];
        string[] paths = names
            .Select(name => Path.Combine(directory, name))
            .ToArray();
        using var logs = new LogCapture();
        VoiceViewModel model = Model(
            merge: (sources, _) => Task.FromResult(new VoiceSourcePool(merged, directory, sources)));

        await model.AcceptForReviewAsync(paths);

        IReadOnlyList<LogEvent> information = logs.AtLevel(LogEventLevel.Information);
        Assert.Equal(2, information.Count);
        LogEvent start = Assert.Single(information, logEvent => Message(logEvent).Contains("batch started", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("3 file", Message(start), StringComparison.OrdinalIgnoreCase);
        LogEvent completion = Assert.Single(information, logEvent => Message(logEvent).Contains("batch completed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("3 word", Message(completion), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 speaker group", Message(completion), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0 hidden", Message(completion), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("3 file", Message(completion), StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"in \d+\.\d s", Message(completion));

        IReadOnlyList<LogEvent> debug = logs.AtLevel(LogEventLevel.Debug);
        Assert.Contains(debug, logEvent => Message(logEvent).Contains(merged, StringComparison.Ordinal));
        foreach (string path in paths)
            Assert.Contains(debug, logEvent => Message(logEvent).Contains(path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_review_logs_one_information_line_with_the_file_count()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-cancel-logging");
        string merged = Path.Combine(directory, "merged.wav");
        File.WriteAllBytes(merged, [0]);
        using var logs = new LogCapture();
        VoiceViewModel model = Model(
            transcribe: async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return [];
            },
            merge: (sources, _) => Task.FromResult(new VoiceSourcePool(merged, directory, sources)));

        string[] sources = ["one.mp3", "two.mp3"];
        Task review = model.AcceptForReviewAsync(sources);
        model.CancelTranscription();
        await review;

        LogEvent cancelled = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Message(logEvent).Contains("cancelled", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("2 file", Message(cancelled), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Saving_a_group_logs_one_start_and_one_completion_with_the_package()
    {
        string package = Path.Combine(WorkPaths.NewCaseDirectory("voice-save-logging"), "001");
        var saved = new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), []);
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromResult(saved));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);
        int before = logs.AtLevel(LogEventLevel.Information).Count;

        await model.SaveGroupAsync(model.SpeakerGroups[0]);

        LogEvent[] information = [.. logs.AtLevel(LogEventLevel.Information).Skip(before)];
        LogEvent start = Assert.Single(
            information,
            logEvent => Message(logEvent).Contains("save started", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("001", Message(start), StringComparison.Ordinal);
        Assert.Contains("2 clip", Message(start), StringComparison.OrdinalIgnoreCase);
        LogEvent completion = Assert.Single(
            information,
            logEvent => Message(logEvent).Contains("save completed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(package, Message(completion), StringComparison.Ordinal);
        Assert.Contains("2 clip", Message(completion), StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"in \d+\.\d s", Message(completion));
        Assert.Contains(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Message(logEvent).Contains("chapter.mp3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_typed_save_refusal_logs_one_warning_with_the_exception()
    {
        var refusal = new VoicePackageSaveException("The package refused the save.");
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromException<VoicePackageSaveResult>(refusal));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);

        await model.SaveGroupAsync(model.SpeakerGroups[0]);

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Same(refusal, warning.Exception);
        Assert.DoesNotContain(logs.Events, logEvent => logEvent.Level == LogEventLevel.Error);
    }

    [Fact]
    public async Task An_unexpected_save_failure_logs_one_error_with_the_exception()
    {
        var failure = new InvalidOperationException("The save path disappeared.");
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromException<VoicePackageSaveResult>(failure));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);

        await model.SaveGroupAsync(model.SpeakerGroups[0]);

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.Same(failure, error.Exception);
    }

    [Fact]
    public async Task A_cancelled_save_logs_no_failure()
    {
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromCanceled<VoicePackageSaveResult>(new CancellationToken(true)));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);

        await model.SaveGroupAsync(model.SpeakerGroups[0]);

        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.Level is LogEventLevel.Warning or LogEventLevel.Error);
    }

    [Fact]
    public void A_changed_configuration_logs_one_information_with_the_path_and_the_changed_field()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-logging");
        ConfigDocument document = TestSettings.Document(directory);
        using var logs = new LogCapture();

        document.Save(document.Current with { EdgeConcurrency = 3 });

        LogEvent written = Assert.Single(logs.AtLevel(LogEventLevel.Information));
        Assert.Contains(ConfigStore.PathFor(directory), Message(written), StringComparison.Ordinal);
        Assert.Contains("edge", Message(written), StringComparison.Ordinal);
        Assert.DoesNotContain("phonon", Message(written), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_unchanged_configuration_logs_debug_only()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-unchanged");
        ConfigDocument document = TestSettings.Document(directory);
        using var logs = new LogCapture();

        document.Save(document.Current);

        Assert.Empty(logs.AtLevel(LogEventLevel.Information));
        Assert.Single(logs.AtLevel(LogEventLevel.Debug));
    }

    [Fact]
    public void A_failed_configuration_write_logs_one_error_with_the_path_and_the_exception()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-failure");
        string blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        ConfigDocument document = new(TestSettings.Config(blocked), blocked);
        using var logs = new LogCapture();

        Assert.Throws<BootstrapFailedException>(
            () => document.Save(document.Current with { EdgeConcurrency = 3 }));

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.IsType<BootstrapFailedException>(error.Exception);
        Assert.Contains(ConfigStore.PathFor(blocked), Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public void An_import_logs_one_information_summary_with_the_path_and_counts()
    {
        string directory = WorkPaths.NewCaseDirectory("config-import-logging");
        SettingsViewModel settings = TestSettings.For(directory);
        string importPath = Path.Combine(directory, "imported.json");
        File.WriteAllText(
            importPath,
            """{ "edge": { "concurrency": 7 }, "unknown_key": true }""");
        settings.PickConfigImportPath = () => importPath;
        using var logs = new LogCapture();

        settings.ImportConfigCommand.Execute(null);

        LogEvent summary = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Message(logEvent).Contains("imported", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(importPath, Message(summary), StringComparison.Ordinal);
        Assert.Contains("applied 1", Message(summary), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ignored 1", Message(summary), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_parse_failure_logs_one_error_with_the_import_path()
    {
        string directory = WorkPaths.NewCaseDirectory("config-import-parse-failure");
        SettingsViewModel settings = TestSettings.For(directory);
        string importPath = Path.Combine(directory, "broken.json");
        File.WriteAllText(importPath, "{ not json");
        settings.PickConfigImportPath = () => importPath;
        using var logs = new LogCapture();

        settings.ImportConfigCommand.Execute(null);

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.IsType<BootstrapFailedException>(error.Exception);
        Assert.Contains(importPath, Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_failure_during_import_is_logged_once_with_the_exception()
    {
        string directory = WorkPaths.NewCaseDirectory("config-import-write-failure");
        string blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        SettingsViewModel settings = TestSettings.For(blocked);
        string importPath = Path.Combine(directory, "imported.json");
        File.WriteAllText(importPath, """{ "edge": { "concurrency": 7 } }""");
        settings.PickConfigImportPath = () => importPath;
        using var logs = new LogCapture();

        settings.ImportConfigCommand.Execute(null);

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.IsType<BootstrapFailedException>(error.Exception);
        Assert.Contains(ConfigStore.PathFor(blocked), Message(error), StringComparison.Ordinal);
    }
}
