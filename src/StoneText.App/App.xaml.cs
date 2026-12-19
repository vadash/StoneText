using System.Windows;
using System.Windows.Threading;
using StoneText.App.BookProcessing;
using Serilog;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.Bootstrap;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Logging;
using StoneText.App.OmniVoice;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;

namespace StoneText.App;

public partial class App : Application
{
    // Roots the lifetime mutex and DATA lock across the whole async UI lifetime; the OS releases
    // both handles when the process dies, including on a crash.
    private static BootstrapEnvironment? _bootstrap;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Registered before the bootstrap runs: a refusal or a crash inside it must reach the log
        // file, and the fatal path installs a sink when no logger exists yet.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        try
        {
            _bootstrap = AppBootstrap.Run(AppContext.BaseDirectory);
        }
        catch (BootstrapFailedException failure)
        {
            ReportFatal(failure.Message);
            return;
        }

        string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        Log.ForContext<App>().Information(
            "StoneText {Version} started; data root {DataRoot}; file log keeps information and above; configured level {Level}.",
            version,
            _bootstrap.Config.DataRoot,
            _bootstrap.Config.LogLevel);

        ApplicationFolder folder = _bootstrap.Folder;
        var edgeProvider = new EdgeProvider(new EdgeProviderOptions
        {
            // The published bundle layout: interpreter, worker script, and vendored packages under
            // the application folder; the bundle build stages exactly these paths.
            PythonExecutable = folder.EdgePythonExecutable,
            WorkerScript = folder.EdgeWorkerScript,
            WorkingDirectory = folder.Root,
            RuntimeRevision = folder.WorkerRevision,
            ConfiguredConcurrency = _bootstrap.Config.EdgeConcurrency,
        });

        // The provider set is assembled once here and handed to both the workflow and the window,
        // so the workflow and the casting previews resolve the same providers by their ids.
        // Phonon is local, so its plan is pinned from the startup topology: the device chooses the
        // CPU thread budget plan or the GPU request plan, and each child is pinned to one core.
        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(
            _bootstrap.Config.PhononDevice,
            folder.PhononRoot);
        // OmniVoice is a staged CUDA-only runtime: the manifest names its own revision and model
        // snapshot, and the catalog and model live beside the worker the bundle stages.
        OmniVoiceRuntime omniVoiceRuntime = folder.OmniVoice;
        var omniVoiceProvider = new OmniVoiceProvider(new OmniVoiceProviderOptions
        {
            PythonExecutable = folder.OmniVoicePythonExecutable,
            WorkerScript = folder.OmniVoiceWorkerScript,
            WorkingDirectory = folder.Root,
            ModelHome = folder.HuggingFaceModels,
            ModelRevision = omniVoiceRuntime.ModelRevision,
            RuntimeRevision = omniVoiceRuntime.RuntimeRevision,
            WorkerCount = _bootstrap.Config.OmniVoiceGpuRequests,
            CustomVoiceAreaRoot = Path.Combine(
                Path.GetFullPath(_bootstrap.Config.DataRoot), "voices", OmniVoiceProvider.ProviderId),
        });
        var providers = new TtsProviderRegistry(
            edgeProvider,
            new PhononProvider(new PhononProviderOptions
            {
                Variant = variant,
                LaunchPlan = _bootstrap.Config.PhononDevice == PhononDevice.Cuda
                    ? ChildLaunchPlan.ForGpuRequests(_bootstrap.Topology, _bootstrap.Config.PhononGpuRequests)
                    : ChildLaunchPlan.ForSynthesis(_bootstrap.Topology, _bootstrap.Config.PhononCpuThreads),
                Deadline = TimeSpan.FromMinutes(10),
                // Custom voices are folders under DATA/voices/phonon; their tensors are staged into
                // a derived catalog because ptts reads only paths inside the catalog folder it gets.
                CustomVoiceAreaRoot = Path.Combine(
                    Path.GetFullPath(_bootstrap.Config.DataRoot), "voices", PhononProvider.ProviderId),
                CustomCatalogRoot = Path.Combine(
                    Path.GetFullPath(_bootstrap.Config.DataRoot), "catalog", PhononProvider.ProviderId),
            }),
            omniVoiceProvider);

        // The policy is created once here and frozen into the conversion checkpoint, so later
        // slices never re-read configuration.
        var outputPolicy = OutputPolicy.Create(
            _bootstrap.Config.ExportBitrateBps,
            _bootstrap.Config.ExportCompressionLevel,
            _bootstrap.Config.SentenceGapMs,
            _bootstrap.Config.ParagraphGapMs,
            _bootstrap.Config.EqualizerEnabled,
            _bootstrap.Config.DeEsserEnabled,
            _bootstrap.Config.CompressorEnabled,
            _bootstrap.Config.SilenceRemovalEnabled,
            _bootstrap.Config.NormalizeEnabled,
            _bootstrap.Config.FadeInEnabled,
            _bootstrap.Config.ChapterGapMs,
            _bootstrap.Config.HeadingGapMs,
            _bootstrap.Config.SceneBreakGapMs,
            _bootstrap.Config.RoleSwitchGapMs,
            verifySynthesis: VerifySynthesisModeNames.Name(_bootstrap.Config.VerifySynthesis),
            container: _bootstrap.Config.ExportContainer);
        // The Settings screen edits the record loaded above through one document; it never reads
        // config.json itself. The workflow reads the same document's bans when it plans a cast.
        var document = new ConfigDocument(_bootstrap.Config, AppContext.BaseDirectory);
        var workflow = new BookWorkflow(new BookWorkflowDependencies
        {
            DataRoot = _bootstrap.Config.DataRoot,
            NewConversionId = () => Guid.NewGuid().ToString("D"),
            Analyze = new BookNlpAnalyzer(_bootstrap.Folder.BookNlp).Analyze,
            CreateImporter = () => new CalibreImporter(folder.ResolveCalibre()),
            Providers = providers,
            OutputPolicy = outputPolicy,
            RequestedConcurrency = _bootstrap.Config.EdgeConcurrency,
            ExportConcurrency = _bootstrap.Config.ExportConcurrency,
            ValidationParallelism = Math.Max(1, Math.Min(_bootstrap.Topology.LogicalProcessorCount, 8)),
            // The encoder is created only when export starts, so an unstaged FFmpeg pair fails
            // that export instead of the launch.
            CreateExportEncoder = () => new BundledOpusPartEncoder(_bootstrap.Folder.ResolveFfmpeg()),
            CreateM4bPackager = () => new BundledM4bPackager(_bootstrap.Folder.ResolveFfmpeg()),
            // The commit gate's pop check reads the same bundled pair, resolved once per run; a
            // missing pair warns instead of failing a synthesis the export would prove anyway.
            CreateSampleDecoder = () => new BundledSampleDecoder(_bootstrap.Folder.ResolveFfmpeg()),
            // The verification audit's Whisper session runs the bundled STT worker's
            // transcribe-only op. A missing STT runtime warns and leaves the audit unbound,
            // exactly like the sample decoder above, so synthesis never stops over a diagnostic.
            CreateSynthesisTranscriber = () =>
            {
                var launch = new VoiceSttLaunch(folder.Root);
                if (!File.Exists(launch.PythonExecutable) || !File.Exists(launch.WorkerScript))
                {
                    Log.Warning(
                        "The STT runtime is missing ({PythonExecutable}, {WorkerScript}); synthesis verification is skipped.",
                        launch.PythonExecutable,
                        launch.WorkerScript);
                    return null;
                }
                var job = JobObject.CreateKillOnClose();
                var client = new SttWorkerClient(job);
                return new SttSynthesisTranscriber(
                    client, job, launch.PythonExecutable, launch.WorkerScript, launch.WorkingDirectory);
            },
            ExcludedVoices = () => document.BannedReferences,
            RememberedVoices = () => document.RememberedVoices,
            PronunciationLexiconSource =
                bookStem => PronunciationLexicon.LoadForBook(_bootstrap.Config.DataRoot, bookStem),
        });
        var window = new MainWindow(
            workflow, providers, document, _bootstrap.Topology, _bootstrap.Folder);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.ForContext<App>().Information("StoneText stopped.");
        AppLog.Shutdown();
        base.OnExit(e);
    }

    private static void Fatal(string message, Exception? exception)
    {
        // A startup that failed before the data root was trusted has no sink yet; this one writes
        // the single line beside the executable and nothing else.
        if (!AppLog.IsInstalled)
            AppLog.Install(AppLog.CreateFatalSink(AppContext.BaseDirectory));

        Log.ForContext<App>().Fatal(exception, "{Message}", message);
        AppLog.Shutdown();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        Fatal(e.Exception.Message, e.Exception);

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // The runtime may carry a payload that is not an exception, so the text is the message
        // when there is nothing to attach.
        if (e.ExceptionObject is Exception failure)
            Fatal(failure.Message, failure);
        else
            Fatal(e.ExceptionObject.ToString() ?? "Unhandled exception.", null);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.ForContext<App>().Error(e.Exception, "An unobserved task exception was not awaited.");
        e.SetObserved();
    }

    private void ReportFatal(string message)
    {
        // The log line goes first because Fatal flushes and closes the sink: the file holds the
        // cause before stderr and the dialog report it.
        Fatal(message, null);
        // stderr is the automation-observable copy of the visible dialog; the MessageBox is the
        // user-facing surface and exits the app once acknowledged.
        Console.Error.WriteLine(message);
        MessageBox.Show(message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
