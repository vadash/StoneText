using System.Globalization;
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
/// The voice review and save lifecycle plus configuration writes in the forensic log: named
/// events carry structured paths, counts, and durations at their intended levels; refusals and
/// unexpected failures keep the exception object that caused them.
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

    private static bool IsEvent(LogEvent logEvent, string eventName)
    {
        string text = logEvent.MessageTemplate.Text;
        return text.StartsWith(eventName + " ", StringComparison.Ordinal)
            || text.StartsWith(eventName + ":", StringComparison.Ordinal);
    }

    private static object? Property(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out LogEventPropertyValue? value)
            && value is ScalarValue { Value: not null } scalar
            ? scalar.Value
            : null;

    private static string? Text(LogEvent logEvent, string property) =>
        Convert.ToString(Property(logEvent, property), CultureInfo.InvariantCulture);

    private static int? Number(LogEvent logEvent, string property) =>
        int.TryParse(Text(logEvent, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;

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
    public async Task Accepting_three_files_logs_named_batch_events_with_structured_paths_and_counts()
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
        LogEvent start = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice review batch started"));
        Assert.Equal(3, Number(start, "Count"));
        LogEvent completion = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice review batch completed"));
        Assert.Equal(3, Number(completion, "Words"));
        Assert.Equal(1, Number(completion, "Groups"));
        Assert.Equal(0, Number(completion, "Hidden"));
        Assert.Equal(3, Number(completion, "Files"));
        Assert.True(Property(completion, "Elapsed") is double elapsed && elapsed >= 0);

        IReadOnlyList<LogEvent> debug = logs.AtLevel(LogEventLevel.Debug);
        LogEvent sourcesEvent = Assert.Single(debug, logEvent => IsEvent(logEvent, "Voice review batch sources"));
        Assert.Equal(string.Join(", ", paths), Text(sourcesEvent, "Files"));
        LogEvent mergedEvent = Assert.Single(debug, logEvent => IsEvent(logEvent, "Voice review merged"));
        Assert.Equal(3, Number(mergedEvent, "Count"));
        Assert.Equal(merged, Text(mergedEvent, "Merged"));
    }

    [Fact]
    public async Task A_cancelled_review_logs_named_start_and_cancellation_events_with_the_file_count()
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

        IReadOnlyList<LogEvent> information = logs.AtLevel(LogEventLevel.Information);
        Assert.Equal(2, information.Count);
        LogEvent start = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice review batch started"));
        Assert.Equal(2, Number(start, "Count"));
        LogEvent cancelled = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice review batch cancelled"));
        Assert.Equal(2, Number(cancelled, "Count"));
        LogEvent[] sourceEvents = [.. logs.AtLevel(LogEventLevel.Debug)
            .Where(logEvent => IsEvent(logEvent, "Voice review batch sources"))];
        Assert.Equal(2, sourceEvents.Length);
        Assert.All(sourceEvents, logEvent => Assert.Equal(string.Join(", ", sources), Text(logEvent, "Files")));
    }

    [Fact]
    public async Task Saving_a_group_logs_named_start_and_completion_events_with_the_package()
    {
        string package = Path.Combine(WorkPaths.NewCaseDirectory("voice-save-logging"), "001");
        var saved = new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), [], "omnivoice", null);
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromResult(saved));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);
        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];
        group.Name = "Narration";
        int before = logs.AtLevel(LogEventLevel.Information).Count;

        await model.SaveGroupAsync(group);

        LogEvent[] information = [.. logs.AtLevel(LogEventLevel.Information).Skip(before)];
        Assert.Equal(2, information.Length);
        LogEvent start = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice save started"));
        Assert.Equal("Narration", Text(start, "Name"));
        Assert.Equal(2, Number(start, "Clips"));
        LogEvent completion = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice save completed"));
        Assert.Equal("Narration", Text(completion, "Name"));
        Assert.Equal(package, Text(completion, "Package"));
        Assert.Equal(2, Number(completion, "Clips"));
        Assert.True(Property(completion, "Elapsed") is double elapsed && elapsed >= 0);
        LogEvent source = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => IsEvent(logEvent, "Voice save source"));
        Assert.Equal("Narration", Text(source, "Name"));
        Assert.Equal("chapter.mp3", Text(source, "Source"));
    }

    [Fact]
    public async Task A_typed_save_refusal_logs_one_named_warning_with_the_exception()
    {
        var refusal = new VoicePackageSaveException("The package refused the save.");
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromException<VoicePackageSaveResult>(refusal));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);
        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];
        group.Name = "Narration";

        await model.SaveGroupAsync(group);

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.True(IsEvent(warning, "Voice save refused"));
        Assert.Equal("Narration", Text(warning, "Name"));
        Assert.Equal(refusal.Message, Text(warning, "Message"));
        Assert.Same(refusal, warning.Exception);
        Assert.DoesNotContain(logs.Events, logEvent => logEvent.Level == LogEventLevel.Error);
    }

    [Fact]
    public async Task An_unexpected_save_failure_logs_one_named_error_with_the_exception()
    {
        var failure = new InvalidOperationException("The save path disappeared.");
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromException<VoicePackageSaveResult>(failure));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);
        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];
        group.Name = "Narration";

        await model.SaveGroupAsync(group);

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.True(IsEvent(error, "Voice save failed"));
        Assert.Equal("Narration", Text(error, "Name"));
        Assert.Equal(failure.Message, Text(error, "Message"));
        Assert.Same(failure, error.Exception);
    }

    [Fact]
    public async Task A_cancelled_save_logs_start_but_no_completion_or_failure()
    {
        using var logs = new LogCapture();
        VoiceViewModel model = Model(save: (_, _) => Task.FromCanceled<VoicePackageSaveResult>(new CancellationToken(true)));
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);
        int before = logs.AtLevel(LogEventLevel.Information).Count;

        await model.SaveGroupAsync(model.SpeakerGroups[0]);

        LogEvent[] information = [.. logs.AtLevel(LogEventLevel.Information).Skip(before)];
        LogEvent start = Assert.Single(information, logEvent => IsEvent(logEvent, "Voice save started"));
        Assert.Equal(2, Number(start, "Clips"));
        Assert.DoesNotContain(information, logEvent => IsEvent(logEvent, "Voice save completed"));
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.Level is LogEventLevel.Warning or LogEventLevel.Error);
    }

    [Fact]
    public void A_changed_configuration_logs_one_named_information_event_with_structured_fields()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-logging");
        ConfigDocument document = TestSettings.Document(directory);
        using var logs = new LogCapture();

        document.Save(document.Current with { EdgeConcurrency = 3 });

        LogEvent written = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => IsEvent(logEvent, "Configuration written"));
        Assert.Equal(ConfigStore.PathFor(directory), Text(written, "Path"));
        Assert.Equal("edge", Text(written, "Fields"));
    }

    [Fact]
    public void An_unchanged_configuration_logs_one_named_debug_event_only()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-unchanged");
        ConfigDocument document = TestSettings.Document(directory);
        using var logs = new LogCapture();

        document.Save(document.Current);

        Assert.Empty(logs.AtLevel(LogEventLevel.Information));
        LogEvent unchanged = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => IsEvent(logEvent, "Configuration unchanged"));
        Assert.Equal(ConfigStore.PathFor(directory), Text(unchanged, "Path"));
    }

    [Fact]
    public void A_failed_configuration_write_logs_one_named_error_with_the_path_and_exception()
    {
        string directory = WorkPaths.NewCaseDirectory("config-write-failure");
        string blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        ConfigDocument document = new(TestSettings.Config(blocked), blocked);
        using var logs = new LogCapture();

        BootstrapFailedException failure = Assert.Throws<BootstrapFailedException>(
            () => document.Save(document.Current with { EdgeConcurrency = 3 }));

        LogEvent error = Assert.Single(
            logs.AtLevel(LogEventLevel.Error),
            logEvent => IsEvent(logEvent, "Configuration write failed"));
        Assert.Equal(ConfigStore.PathFor(blocked), Text(error, "Path"));
        Assert.Equal(failure.Message, Text(error, "Message"));
        Assert.Same(failure, error.Exception);
    }

    [Fact]
    public void An_import_logs_one_named_information_summary_with_structured_path_and_counts()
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
            logEvent => IsEvent(logEvent, "Configuration imported"));
        Assert.Equal(importPath, Text(summary, "Path"));
        Assert.Equal(1, Number(summary, "Applied"));
        Assert.Equal(30, Number(summary, "Kept"));
        Assert.Equal(1, Number(summary, "Ignored"));
    }

    [Fact]
    public void A_parse_failure_logs_one_named_error_with_the_import_path_and_exception()
    {
        string directory = WorkPaths.NewCaseDirectory("config-import-parse-failure");
        SettingsViewModel settings = TestSettings.For(directory);
        string importPath = Path.Combine(directory, "broken.json");
        File.WriteAllText(importPath, "{ not json");
        settings.PickConfigImportPath = () => importPath;
        using var logs = new LogCapture();

        settings.ImportConfigCommand.Execute(null);

        LogEvent error = Assert.Single(
            logs.AtLevel(LogEventLevel.Error),
            logEvent => IsEvent(logEvent, "Configuration import failed"));
        BootstrapFailedException failure = Assert.IsType<BootstrapFailedException>(error.Exception);
        Assert.Equal(importPath, Text(error, "Path"));
        Assert.Equal(failure.Message, Text(error, "Message"));
    }

    [Fact]
    public void A_write_failure_during_import_logs_once_with_the_path_and_exception()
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

        LogEvent error = Assert.Single(
            logs.AtLevel(LogEventLevel.Error),
            logEvent => IsEvent(logEvent, "Configuration write failed"));
        BootstrapFailedException failure = Assert.IsType<BootstrapFailedException>(error.Exception);
        Assert.Equal(ConfigStore.PathFor(blocked), Text(error, "Path"));
        Assert.Equal(failure.Message, Text(error, "Message"));
    }
}
