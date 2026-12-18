using System.ComponentModel;
using System.Diagnostics;

namespace StoneText.App.Phonon;

/// <summary>
/// The capability question as Windows answers it: one <c>nvidia-smi --query-gpu=compute_cap</c> run
/// in a hidden console under a finite deadline. It starts no CUDA library and does no GPU work, so
/// asking costs one short tool run only. Multiple GPUs report one line each, and the first line
/// (GPU 0) is the one used.
/// </summary>
internal sealed class NvidiaSmiComputeCapabilityProbe : IComputeCapabilityProbe
{
    public const string ToolName = "nvidia-smi.exe";

    /// <summary>The answer a missing or hung tool is given at most; a capability query is quick.</summary>
    public static readonly TimeSpan ProbeDeadline = TimeSpan.FromSeconds(5);

    private const string Arguments = "--query-gpu=compute_cap --format=csv,noheader";

    /// <summary>How long a terminated probe may take to die before it is abandoned.</summary>
    private static readonly TimeSpan ReapDeadline = TimeSpan.FromSeconds(5);

    private const int EvidenceTailChars = 2000;

    private readonly object _gate = new();
    private ComputeCapabilityProbeResult? _firstResult;

    public static NvidiaSmiComputeCapabilityProbe Instance { get; } = new();

    private NvidiaSmiComputeCapabilityProbe()
    {
    }

    /// <summary>
    /// Answers from the first probe result for this process, so Phonon and OmniVoice share one
    /// nvidia-smi run. The lock holds concurrent callers until the first run finishes instead of
    /// spawning a second tool.
    /// </summary>
    public ComputeCapabilityProbeResult Probe(TimeSpan deadline)
    {
        lock (_gate)
        {
            if (_firstResult is { } cached)
                return cached;
            ComputeCapabilityProbeResult result = RunProbe(deadline);
            _firstResult = result;
            return result;
        }
    }

    private static ComputeCapabilityProbeResult RunProbe(TimeSpan deadline)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(ToolName, Arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Missing, null, "");
        }
        // Both pipes drain concurrently from the start: a chatty tool that fills stderr would
        // otherwise block the child while the parent waits on exit.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Milliseconds(deadline)))
        {
            Terminate(process);
            _ = WaitForDrain(stdout, stderr, ReapDeadline);
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.TimedOut, null, "");
        }
        if (!WaitForDrain(stdout, stderr, ReapDeadline))
        {
            Terminate(process);
            _ = WaitForDrain(stdout, stderr, ReapDeadline);
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.TimedOut, null, "");
        }
        if (process.ExitCode != 0)
        {
            string detail = stderr.IsCompletedSuccessfully ? stderr.Result.Trim() : "";
            string evidence = detail.Length == 0
                ? $"exit code {process.ExitCode}"
                : $"exit code {process.ExitCode}: {Tail(detail, EvidenceTailChars)}";
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Failed, null, evidence);
        }
        return Parse(stdout.IsCompletedSuccessfully ? stdout.Result : "");
    }

    /// <summary>
    /// Reads the first non-empty line as <c>major.minor</c>. Anything else is
    /// <see cref="ComputeCapabilityProbeStatus.Malformed"/> with the line kept as evidence, so the
    /// provider can name what the tool actually printed.
    /// </summary>
    internal static ComputeCapabilityProbeResult Parse(string output)
    {
        string? line = null;
        foreach (string candidate in output.Split('\n'))
        {
            string trimmed = candidate.Trim();
            if (trimmed.Length > 0)
            {
                line = trimmed;
                break;
            }
        }
        if (line is null)
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.NoValue, null, "");
        int separator = line.IndexOf('.');
        if (separator < 0
            || line.IndexOf('.', separator + 1) >= 0
            || !int.TryParse(line.AsSpan(0, separator), out int major)
            || !int.TryParse(line.AsSpan(separator + 1), out int minor)
            || major < 0
            || minor < 0)
        {
            return new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Malformed, null, line);
        }
        return new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.Reported, new Version(major, minor), "");
    }

    private static bool WaitForDrain(Task first, Task second, TimeSpan limit)
    {
        Task all = Task.WhenAll(first, second);
        try
        {
            return all.Wait(limit);
        }
        catch (AggregateException)
        {
            return all.IsCompleted;
        }
    }

    private static string Tail(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[^maxChars..];

    /// <summary>
    /// A deadline that cannot be represented as a wait is clamped, so a caller's bad value never
    /// turns into an exception or an unbounded wait.
    /// </summary>
    private static int Milliseconds(TimeSpan deadline)
    {
        double milliseconds = deadline.TotalMilliseconds;
        if (double.IsNaN(milliseconds) || milliseconds < 1)
            return 1;
        return milliseconds > int.MaxValue ? int.MaxValue : (int)milliseconds;
    }

    /// <summary>Kills the whole tree, because nvidia-smi may have started helpers, then reaps bounded.</summary>
    private static void Terminate(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It exited between the wait and the kill, so there is no tree left to terminate.
        }
        process.WaitForExit(Milliseconds(ReapDeadline));
    }
}
