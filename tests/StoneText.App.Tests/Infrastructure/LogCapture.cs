using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Captures Serilog events written by product code under test and restores the previous process
/// logger on disposal. Product types hold their context logger in a static field, so the test
/// assembly installs one forwarding logger at module load; every captured static field writes
/// through that logger, and a capture swaps only the sink it forwards to.
/// </summary>
public sealed class LogCapture : IDisposable
{
    private readonly ILogger _previous;
    private readonly ILogEventSink? _previousRelay;
    private readonly InMemoryLogSink _sink = new();
    private bool _disposed;

    public LogCapture()
    {
        _previous = Log.Logger;
        _previousRelay = LogCaptureRelay.Swap(_sink);
        try
        {
            // The relay gateway stays installed for the whole test run. A product type that first
            // loads while a capture is active must capture that stable logger, not this test's
            // logger, because the static field outlives the capture.
            Log.Logger = LogCaptureRelay.Gateway;
        }
        catch
        {
            LogCaptureRelay.Swap(_previousRelay);
            throw;
        }
    }

    public IReadOnlyList<LogEvent> Events => _sink.Events;

    public IReadOnlyList<LogEvent> AtLevel(LogEventLevel level) =>
        [.. _sink.Events.Where(logEvent => logEvent.Level == level)];

    /// <summary>True when any captured message contains <paramref name="text"/>, ignoring case.</summary>
    public bool ContainsMessage(string text) =>
        _sink.Events.Any(logEvent => MessageContains(logEvent, text));

    /// <summary>The captured events whose rendered message contains <paramref name="text"/>, ignoring case.</summary>
    public IReadOnlyList<LogEvent> WithMessage(string text) =>
        [.. _sink.Events.Where(logEvent => MessageContains(logEvent, text))];

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Log.Logger = _previous;
        LogCaptureRelay.Swap(_previousRelay);
    }

    private static bool MessageContains(LogEvent logEvent, string text) =>
        logEvent.RenderMessage().Contains(text, StringComparison.OrdinalIgnoreCase);

    private sealed class InMemoryLogSink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events => [.. _events];

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}

/// <summary>
/// The logger every product static field captures at type load. It forwards to the sink of the
/// active capture, or to nothing when no test is capturing.
/// </summary>
internal static class LogCaptureRelay
{
    private static readonly RelaySink Relay = new();

    private static readonly ILogger GatewayLogger = new LoggerConfiguration()
        .MinimumLevel.Verbose()
        .WriteTo.Sink(Relay)
        .CreateLogger();

    [ModuleInitializer]
    internal static void Install() => Log.Logger = GatewayLogger;

    internal static ILogger Gateway => GatewayLogger;

    internal static ILogEventSink? Swap(ILogEventSink? next) => Relay.Swap(next);

    private sealed class RelaySink : ILogEventSink
    {
        private ILogEventSink? _next;

        public void Emit(LogEvent logEvent) => Volatile.Read(ref _next)?.Emit(logEvent);

        public ILogEventSink? Swap(ILogEventSink? next) => Interlocked.Exchange(ref _next, next);
    }
}

[CollectionDefinition("Logging", DisableParallelization = true)]
public sealed class LoggingCollection
{
}
