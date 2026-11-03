using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using StoneText.App.Persistence;

namespace StoneText.App.Logging;

/// <summary>
/// The one place that knows how the application's log file is configured: a daily file under
/// <c>&lt;data&gt;/logs</c> with the retention window and output template fixed here (ADR-0030,
/// ADR-0031). Nothing installs it yet; the bootstrap owns that wiring.
/// </summary>
internal static class AppLog
{
    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";

    private const int RetainedFileCountLimit = 7;

    private static readonly TimeSpan RetainedFileTimeLimit = TimeSpan.FromDays(7);

    private static int _selfLogEnabled;

    /// <summary>Builds the application logger for a trusted data root.</summary>
    internal static Logger Create(AppConfig config, string dataRoot)
    {
        EnsureSelfLog();
        return new LoggerConfiguration()
            .MinimumLevel.Is(ToEventLevel(config.LogLevel))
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
}
