using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using StoneText.App.Persistence;

namespace StoneText.App.Logging;

/// <summary>
/// The one place that knows how the application's log file is configured: a daily file under
/// <c>&lt;data&gt;/logs</c> with the retention window and output template fixed here (ADR-0030,
/// ADR-0031). The file always keeps information and above; the configured level only adds
/// debug verbosity. The bootstrap installs it for the whole process lifetime, and the one
/// shutdown seam flushes it on the way out, including out of a fatal exit.
/// </summary>
internal static class AppLog
{
    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";

    private const int RetainedFileCountLimit = 7;

    private static readonly TimeSpan RetainedFileTimeLimit = TimeSpan.FromDays(7);

    private static int _selfLogEnabled;

    private static int _installed;

    /// <summary>Builds the application logger for a trusted data root.</summary>
    internal static Logger Create(AppConfig config, string dataRoot)
    {
        EnsureSelfLog();
        return new LoggerConfiguration()
            .MinimumLevel.Is(FloorFor(config.LogLevel))
            .WriteTo.File(
                Path.Combine(dataRoot, "logs", "stonetext-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedFileCountLimit,
                retainedFileTimeLimit: RetainedFileTimeLimit,
                outputTemplate: OutputTemplate,
                buffered: false,
                shared: false)
            .CreateLogger();
    }

    /// <summary>
    /// Builds the startup-only logger for a run that fails before the data root is trusted. It
    /// writes Fatal events beside the executable and nothing else.
    /// </summary>
    internal static Logger CreateFatalSink(string appDirectory)
    {
        EnsureSelfLog();
        return new LoggerConfiguration()
            .MinimumLevel.Fatal()
            .WriteTo.File(
                Path.Combine(appDirectory, "logs", "stonetext-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedFileCountLimit,
                retainedFileTimeLimit: RetainedFileTimeLimit,
                outputTemplate: OutputTemplate,
                buffered: false,
                shared: false)
            .CreateLogger();
    }

    /// <summary>True while a logger is installed as <see cref="Log.Logger"/>.</summary>
    internal static bool IsInstalled => Volatile.Read(ref _installed) == 1;

    /// <summary>
    /// Installs <paramref name="logger"/> as the process-wide <see cref="Log.Logger"/>, so every
    /// call site writes through the one sink this class built.
    /// </summary>
    internal static void Install(Logger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        Log.Logger = logger;
        Volatile.Write(ref _installed, 1);
    }

    /// <summary>
    /// Flushes and closes the installed logger exactly once. Shutdown runs on the way out of a
    /// crash, so the second call and a failing sink stay silent: throwing here would replace the
    /// failure being reported.
    /// </summary>
    internal static void Shutdown()
    {
        if (Interlocked.Exchange(ref _installed, 0) == 0)
            return;

        try
        {
            Log.CloseAndFlush();
        }
        catch (Exception exception)
        {
            SelfLog.WriteLine("The logger could not be flushed: {0}", exception);
        }
    }

    private static void EnsureSelfLog()
    {
        if (Interlocked.Exchange(ref _selfLogEnabled, 1) == 0)
        {
            SelfLog.Enable(message => Console.Error.WriteLine(message));
        }
    }

    private static LogEventLevel ToEventLevel(LogLevelSetting level) => level switch
    {
        LogLevelSetting.Error => LogEventLevel.Error,
        LogLevelSetting.Warning => LogEventLevel.Warning,
        LogLevelSetting.Info => LogEventLevel.Information,
        LogLevelSetting.Debug => LogEventLevel.Debug,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unsupported log level."),
    };

    /// <summary>The file floor: information and above always land on disk, so a quiet
    /// configuration still leaves a forensic trace; the setting only adds debug verbosity.</summary>
    private static LogEventLevel FloorFor(LogLevelSetting level) =>
        (LogEventLevel)Math.Min((int)ToEventLevel(level), (int)LogEventLevel.Information);
}
