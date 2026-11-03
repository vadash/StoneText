using System.Windows;
using System.Windows.Threading;
using Serilog;
using StoneText.App.Bootstrap;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Logging;
using StoneText.App.OmniVoice;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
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
            "StoneText {Version} started; data root {DataRoot}; log level {Level}.",
            version,
            _bootstrap.Config.DataRoot,
            _bootstrap.Config.LogLevel);

        var edgeProvider = new EdgeProvider(new EdgeProviderOptions
        {
            // The published bundle layout: interpreter, worker script, and vendored packages under
            // the application folder; the bundle build stages exactly these paths.
            PythonExecutable = Path.Combine(AppContext.BaseDirectory, "runtime", "edge", "python.exe"),
            WorkerScript = Path.Combine(AppContext.BaseDirectory, "workers", "edge", "worker.py"),
            WorkingDirectory = AppContext.BaseDirectory,
            ConfiguredConcurrency = _bootstrap.Config.EdgeConcurrency,
        });

        // The provider set is assembled once here and handed to both the workflow and the window,
        // so the workflow and the casting previews resolve the same providers by their ids.
        // Phonon is local, so its plan is pinned from the startup topology: the device chooses the
        // CPU thread budget plan or the GPU request plan, and each child is pinned to one core.
        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(
            _bootstrap.Config.PhononDevice,
            Path.Combine(AppContext.BaseDirectory, "runtime", "phonon"));
        // OmniVoice is a staged CUDA-only runtime: the manifest names its own revision and model
        // snapshot, and the catalog and model live beside the worker the bundle stages.
        OmniVoiceRuntime omniVoiceRuntime = OmniVoiceRuntime.Read(AppContext.BaseDirectory);
        var omniVoiceProvider = new OmniVoiceProvider(new OmniVoiceProviderOptions
        {
            PythonExecutable = Path.Combine(AppContext.BaseDirectory, "runtime", "omnivoice", "python.exe"),
            WorkerScript = Path.Combine(AppContext.BaseDirectory, "workers", "omnivoice", "worker.py"),
            WorkingDirectory = AppContext.BaseDirectory,
            ModelHome = Path.Combine(AppContext.BaseDirectory, "models", "huggingface"),
            ModelRevision = omniVoiceRuntime.ModelRevision,
            RuntimeRevision = omniVoiceRuntime.RuntimeRevision,
            WorkerCount = _bootstrap.Config.OmniVoiceGpuRequests,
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
            }),
            omniVoiceProvider);

        // The policy is created once here and frozen into the conversion checkpoint, so later
        // slices never re-read configuration.
        var outputPolicy = OutputPolicy.Create(
            _bootstrap.Config.ExportBitrateBps, _bootstrap.Config.ExportCompressionLevel);
        var workflow = new BookWorkflow(
            _bootstrap.Config.DataRoot,
            providers,
            outputPolicy,
            _bootstrap.Config.EdgeConcurrency,
            _bootstrap.Config.ExportConcurrency);
        // The Settings screen edits the record loaded above; it never reads config.json itself.
        var window = new MainWindow(workflow, providers, _bootstrap.Config, _bootstrap.Topology);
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
