using StoneText.App.Activity;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Tests.Fixtures;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using StoneText.App.Workflow;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Shared factories for ViewModels with wide constructors so adding or reshaping a constructor
/// dependency updates one helper instead of dozens of test files.
/// </summary>
internal static class TestViewModels
{
    internal static MainWindowViewModel MainWindow(
        BookWorkflow workflow,
        TtsProviderRegistry? providers = null,
        Action<Action>? marshal = null,
        SettingsViewModel? settings = null,
        IPreviewPlayer? player = null,
        ConfigDocument? document = null,
        bool isDarkTheme = true,
        Action<bool>? applyTheme = null,
        VoiceSttLaunch? sttLaunch = null,
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null,
        VoicePackingSettings? packing = null,
        Func<int?>? llmEntryCount = null,
        Func<OnlineAnalysisRunner>? createOnlineRunner = null,
        Func<int, WorkerLoadSample?>? workerLoadProbe = null,
        Func<DateTimeOffset>? clock = null,
        Func<string, bool>? voiceOpenFolder = null,
        Action<string>? voiceCopyPath = null,
        Func<CarryOverReview, CancellationToken, Task<IReadOnlyList<CarryOverSemanticMatch>>>? semanticMatcher = null,
        Func<string, bool>? confirmDiscard = null,
        Action<Action>? post = null,
        Func<string?>? pickEpubPath = null)
    {
        ConfigDocument resolvedDocument = document ?? TestSettings.Document(workflow.DataRoot);
        SettingsViewModel resolvedSettings = settings ?? new SettingsViewModel(resolvedDocument, TestSettings.Topology);
        var model = new MainWindowViewModel(
            workflow,
            providers ?? new TtsProviderRegistry(),
            marshal ?? (static action => action()),
            resolvedSettings,
            player ?? new ScriptedPreviewPlayer(),
            resolvedDocument,
            isDarkTheme: isDarkTheme,
            applyTheme: applyTheme,
            sttLaunch: sttLaunch,
            transcribe: transcribe,
            save: save,
            merge: merge,
            packing: packing,
            llmEntryCount: llmEntryCount,
            createOnlineRunner: createOnlineRunner,
            workerLoadProbe: workerLoadProbe,
            clock: clock,
            voiceOpenFolder: voiceOpenFolder,
            voiceCopyPath: voiceCopyPath,
            semanticMatcher: semanticMatcher,
            confirmDiscard: confirmDiscard,
            post: post);
        if (pickEpubPath is not null)
            model.PickEpubPath = pickEpubPath;
        return model;
    }

    internal static CastingViewModel Casting(
        BookWorkflow workflow,
        TtsProviderRegistry? providers = null,
        Action<Action>? marshal = null,
        IPreviewPlayer? player = null,
        ConfigDocument? document = null,
        IActivitySink? activity = null,
        Action<Action>? post = null) =>
        new(
            workflow,
            providers ?? new TtsProviderRegistry(),
            marshal ?? (static action => action()),
            player ?? new ScriptedPreviewPlayer(),
            document ?? TestSettings.Document(workflow.DataRoot),
            activity: activity,
            post: post);
}
