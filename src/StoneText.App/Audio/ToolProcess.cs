using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;

namespace StoneText.App.Audio;

/// <summary>One bounded tool invocation's outcome: the exit code and both captured streams.</summary>
internal sealed record ToolRunResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// One bounded tool invocation's outcome when stdout carries binary data: the exit code, the raw
/// bytes, and the trimmed error text.
/// </summary>
internal sealed record ToolBytesResult(int ExitCode, byte[] StandardOutput, string StandardError);

/// <summary>
/// One tool process at a time, owned by a kill-on-close job object: the child starts suspended,
/// takes the low CPU class and very-low IO priority (both read back) before it may run, joins the
/// job before its first instruction, and runs under a finite hard deadline with a caller
/// cancellation. A deadline or cancellation terminates the child tree and is a named failure,
/// never a silent partial result. After the child exits, a pipe that does not drain within the
/// bounded wait terminates the job and is a named failure naming the exit code and drain wait, and
/// a reader fault surfaces instead of an empty stream. One run captures either a text stream or a
/// binary one; the drain reads the child's stdout once, and bounding that stream's size is the
/// caller's problem.
/// </summary>
internal sealed class ToolProcess : IDisposable
{
    private static readonly TimeSpan ReaderDrainLimit = TimeSpan.FromSeconds(30);

    private readonly JobObject _job = JobObject.CreateKillOnClose();
    private readonly TimeSpan _readerDrainLimit;
    private bool _disposed;

    public ToolProcess() : this(ReaderDrainLimit) { }

    internal ToolProcess(TimeSpan readerDrainLimit)
    {
        if (readerDrainLimit <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(readerDrainLimit), "A reader drain limit must be positive.");
        _readerDrainLimit = readerDrainLimit;
    }

    /// <summary>The started child's pid, valid once a run has spawned its process.</summary>
    public int CurrentChildProcessId { get; private set; }

    /// <summary>Runs the tool and decodes its stdout as UTF-8 text.</summary>
    public ToolRunResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        CancellationToken cancellation) =>
        Run(executable, arguments, workingDirectory, deadline, environment: null, cancellation);

    /// <summary>Runs the tool with child-environment overrides and decodes stdout as UTF-8 text.</summary>
    public ToolRunResult Run(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellation)
    {
        ToolBytesResult result = Execute(executable, arguments, workingDirectory, deadline, environment, cancellation);
        using var reader = new StreamReader(new MemoryStream(result.StandardOutput, writable: false), Encoding.UTF8);
        return new ToolRunResult(result.ExitCode, reader.ReadToEnd(), result.StandardError);
    }

    /// <summary>Runs the tool and returns its stdout as the bytes the child wrote.</summary>
    public ToolBytesResult RunBinary(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        CancellationToken cancellation) =>
        RunBinary(executable, arguments, workingDirectory, deadline, environment: null, cancellation);

    /// <summary>Runs the tool with child-environment overrides and returns stdout as bytes.</summary>
    public ToolBytesResult RunBinary(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellation) =>
        Execute(executable, arguments, workingDirectory, deadline, environment, cancellation);

    private ToolBytesResult Execute(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan deadline,
        IReadOnlyDictionary<string, string>? environment,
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
                WinProcess.MergedEnvironment(environment ?? new Dictionary<string, string>(StringComparer.Ordinal)),
                ChildLaunchAttributes.Low,
                out resume);
            CurrentChildProcessId = child.ProcessId;
        }
        catch (Exception ex) when (ex is Win32Exception or ChildLaunchException)
        {
            throw new OpusEncodingException($"Could not start {Path.GetFileName(executable)}: {ex.Message}", ex);
        }

        FileStream? stdoutStream = null;
        FileStream? stderrStream = null;
        Task<byte[]>? stdout = null;
        Task<string>? stderr = null;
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

            stdoutStream = new FileStream(
                new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            stderrStream = new FileStream(
                new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            stdout = Task.Run(() => ReadAllBytes(stdoutStream));
            stderr = Task.Run(() =>
            {
                using var reader = new StreamReader(stderrStream, Encoding.UTF8);
                return reader.ReadToEnd();
            });

            var elapsed = Stopwatch.StartNew();
            while (!child.WaitForExit(25))
            {
                if (cancellation.IsCancellationRequested)
                {
                    TerminateJob(child);
                    WaitForReadersAfterTermination(stdout, stderr);
                    throw new OperationCanceledException("The tool run was cancelled.", cancellation);
                }
                if (elapsed.Elapsed > deadline)
                {
                    TerminateJob(child);
                    WaitForReadersAfterTermination(stdout, stderr);
                    throw new OpusEncodingException(
                        $"{Path.GetFileName(executable)} missed its {deadline.TotalMinutes:0.#}-minute deadline and was terminated.");
                }
            }

            if (!WaitForReaders([stdout, stderr], _readerDrainLimit))
            {
                int exitCode = child.ExitCode;
                TerminateJob(child);
                WaitForReadersAfterTermination(stdout, stderr);
                throw new OpusEncodingException(
                    $"{Path.GetFileName(executable)} exited with code {exitCode}, but its output pipes did not drain within "
                    + $"{_readerDrainLimit.TotalSeconds:0.###} s; the surviving child processes that held them were terminated.");
            }
            ThrowIfReaderFaulted(stdout, "stdout", executable);
            ThrowIfReaderFaulted(stderr, "stderr", executable);
            return new ToolBytesResult(child.ExitCode, stdout.Result, stderr.Result.Trim());
        }
        finally
        {
            // A stream is disposed only after its reader task stopped; disposing it under a blocked
            // synchronous read can corrupt that read. A terminated job closes the pipes, and the
            // bounded wait lets the readers observe EOF before this cleanup runs.
            bool readersDone = (stdout is null || stdout.IsCompleted) && (stderr is null || stderr.IsCompleted);
            if (readersDone)
            {
                stdoutStream?.Dispose();
                stderrStream?.Dispose();
            }
            resume.Dispose();
            if (readersDone)
                child.Dispose();
        }
    }

    private void TerminateJob(WinProcess.StartedChild child)
    {
        _job.Terminate();
        child.WaitForExit(5_000);
    }

    private static void WaitForReadersAfterTermination(params Task[] readers) =>
        _ = WaitForReaders(readers, ReaderDrainLimit);

    private static bool WaitForReaders(IReadOnlyList<Task> readers, TimeSpan limit)
    {
        Task all = Task.WhenAll(readers);
        try
        {
            return all.Wait(limit);
        }
        catch (AggregateException)
        {
            return all.IsCompleted;
        }
    }

    private static void ThrowIfReaderFaulted(Task reader, string streamName, string executable)
    {
        if (reader.IsFaulted)
        {
            Exception cause = reader.Exception!.GetBaseException();
            throw new OpusEncodingException(
                $"Could not read {streamName} from {Path.GetFileName(executable)}: {cause.Message}", cause);
        }
        if (reader.IsCanceled)
        {
            throw new OpusEncodingException(
                $"Reading {streamName} from {Path.GetFileName(executable)} stopped before it completed.");
        }
    }

    /// <summary>
    /// Reads the child's stdout pipe once, as raw bytes, into a buffer sized to the payload. The
    /// text path decodes those same bytes after the drain, so no run reads the pipe twice.
    /// </summary>
    private static byte[] ReadAllBytes(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer, 64 * 1024);
        return buffer.ToArray();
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
