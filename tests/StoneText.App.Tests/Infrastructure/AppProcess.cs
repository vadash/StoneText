using System.Diagnostics;
using Xunit;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>A StoneText process running on an isolated desktop; disposal kills it.</summary>
internal sealed class AppProcess : IDisposable
{
    private readonly StreamReader _stdout;
    private readonly StreamReader _stderr;

    public AppProcess(Process process, StreamReader stdout, StreamReader stderr)
    {
        Process = process;
        _stdout = stdout;
        _stderr = stderr;
    }

    public Process Process { get; }

    /// <summary>Reads one stderr line, failing the wait when nothing arrives in time.</summary>
    public async Task<string> ReadStdErrLineAsync(TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            return await _stderr.ReadLineAsync(cancellation.Token) ?? string.Empty;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"StoneText wrote no stderr line within {timeout.TotalSeconds:F0}s.");
        }
    }

    /// <summary>Drains whatever stderr holds right now (used after kills).</summary>
    public async Task<string> DrainStdErrAsync(TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            return await _stderr.ReadToEndAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
    }

    /// <summary>Asserts the app is still running after the delay, with stderr content on failure.</summary>
    public async Task AssertAliveAfterAsync(TimeSpan delay)
    {
        await Task.Delay(delay);
        if (Process.HasExited)
        {
            string stderr = await DrainStdErrAsync(TimeSpan.FromSeconds(2));
            Assert.Fail($"StoneText exited early with code {Process.ExitCode}. stderr: {stderr}");
        }
    }

    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
                Process.Kill(entireProcessTree: true);
            Process.WaitForExit(10000);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        Process.Dispose();
        _stdout.Dispose();
        _stderr.Dispose();
    }
}
