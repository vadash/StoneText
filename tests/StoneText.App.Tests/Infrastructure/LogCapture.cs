using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Captures Serilog events written by product code under test in the current async execution
/// context. Product types hold their context logger in a static field, so the test assembly
/// installs one forwarding gateway at module load; each capture binds an AsyncLocal sink so
/// parallel test classes never cross-talk.
/// </summary>
public sealed class LogCapture : IDisposable
{
    private readonly ILogEventSink? _previousRelay;
    private readonly InMemoryLogSink _sink = new();
    private bool _disposed;

    public LogCapture()
    {
        _previousRelay = LogCaptureRelay.Swap(_sink);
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
        private readonly AsyncLocal<ILogEventSink?> _current = new();

        public void Emit(LogEvent logEvent) => _current.Value?.Emit(logEvent);

        public ILogEventSink? Swap(ILogEventSink? next)
        {
            ILogEventSink? previous = _current.Value;
            _current.Value = next;
            return previous;
        }
    }
}
