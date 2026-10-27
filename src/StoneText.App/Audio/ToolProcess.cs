using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;

namespace StoneText.App.Audio;

/// <summary>One bounded tool invocation's outcome: the exit code and both captured streams.</summary>
internal sealed record ToolRunResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// One tool process at a time, owned by a kill-on-close job object: the child starts suspended,
/// takes the low CPU class and very-low IO priority (both read back) before it may run, joins the
/// job before its first instruction, and runs under a finite hard deadline with a caller
/// cancellation. A deadline or cancellation kills the child tree and is a named failure, never a
/// silent partial result.
/// </summary>
internal sealed class ToolProcess : IDisposable
{
    private static readonly TimeSpan ReaderDrainLimit = TimeSpan.FromSeconds(30);

    private readonly JobObject _job = JobObject.CreateKillOnClose();
    private bool _disposed;

    /// <summary>The started child's pid, valid once a run has spawned its process.</summary>
    public int CurrentChildProcessId { get; private set; }

    public ToolRunResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (deadline <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(deadline), "A tool run always needs a finite positive deadline.");

        string commandLine = string.Join(' ', arguments.Select(QuoteArgument));
        WinProcess.StartedChild child;
        WinProcess.ISuspendedChildResumer resume;
        try
        {
            child = WinProcess.StartSuspended(
                executable,
                commandLine,
                workingDirectory,
                WinProcess.MergedEnvironment(new Dictionary<string, string>(StringComparer.Ordinal)),
                ChildLaunchAttributes.Low,
                out resume);
            CurrentChildProcessId = child.ProcessId;
        }
        catch (Exception ex) when (ex is Win32Exception or ChildLaunchException)
        {
            throw new OpusEncodingException($"Could not start {Path.GetFileName(executable)}: {ex.Message}", ex);
        }

        try
        {
            try
            {
                _job.Assign(child.ProcessHandle);
            }
            catch (Exception ex)
            {
                // A child outside the job must never run; a suspended child must not be stranded.
                child.Kill();
                child.WaitForExit(5_000);
                throw new OpusEncodingException(
                    $"Could not place {Path.GetFileName(executable)} in the conversion's job object: {ex.Message}", ex);
            }
            resume.Resume();

            using var stdoutStream = new FileStream(
                new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            using var stderrStream = new FileStream(
                new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            Task<string> stdout = Task.Run(() => new StreamReader(stdoutStream, Encoding.UTF8).ReadToEnd());
            Task<string> stderr = Task.Run(() => new StreamReader(stderrStream, Encoding.UTF8).ReadToEnd());

            var elapsed = Stopwatch.StartNew();
            while (!child.WaitForExit(25))
            {
                if (cancellation.IsCancellationRequested)
                {
                    child.Kill();
                    child.WaitForExit(5_000);
                    throw new OperationCanceledException("The tool run was cancelled.", cancellation);
                }
                if (elapsed.Elapsed > deadline)
                {
                    child.Kill();
                    child.WaitForExit(5_000);
                    throw new OpusEncodingException(
                        $"{Path.GetFileName(executable)} missed its {deadline.TotalMinutes:0.#}-minute deadline and was terminated.");
                }
            }

            Task.WaitAll([stdout, stderr], ReaderDrainLimit);
            string output = stdout.IsCompletedSuccessfully ? stdout.Result : "";
            string error = stderr.IsCompletedSuccessfully ? stderr.Result : "";
            return new ToolRunResult(child.ExitCode, output, error.Trim());
        }
        finally
        {
            resume.Dispose();
            child.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _job.Dispose();
    }

    /// <summary>
    /// Windows command-line quoting: arguments without whitespace or quotes pass unchanged;
    /// anything else is wrapped, with backslashes before a quote doubled and trailing
    /// backslashes doubled so the closing quote stays a quote.
    /// </summary>
    internal static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && !argument.Any(character => character is ' ' or '\t' or '\n' or '\v' or '"'))
            return argument;

        var quoted = new StringBuilder(argument.Length + 2);
        quoted.Append('"');
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            if (character == '"')
            {
                quoted.Append('\\', (backslashes * 2) + 1).Append('"');
                backslashes = 0;
                continue;
            }
            quoted.Append('\\', backslashes).Append(character);
            backslashes = 0;
        }
        quoted.Append('\\', backslashes * 2).Append('"');
        return quoted.ToString();
    }
}
