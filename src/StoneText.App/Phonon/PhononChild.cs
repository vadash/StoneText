using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Serilog;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;

namespace StoneText.App.Phonon;

/// <summary>
/// One ptts child for one chunk, owned by a kill-on-close job object. It starts suspended, takes
/// the planned scheduling class and the planned core's affinity (both read back before it may run),
/// joins the job before its first instruction, and runs under a finite hard deadline with a caller
/// cancellation. Children of one batch take their slots round-robin, so two concurrent chunks land
/// on different cores instead of contending for one. Cancellation and deadline expiry kill the
/// child; both are named outcomes, never a silent partial file.
/// </summary>
internal sealed class PhononChild
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PhononChild>();

    private static readonly TimeSpan ReaderDrainLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KillReapLimit = TimeSpan.FromSeconds(5);
    private const int StderrTailChars = 16 * 1024;

    private int _nextSlot = -1;

    public PhononChild(PhononProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Deadline, TimeSpan.Zero);
        Options = options;
    }

    private PhononProviderOptions Options { get; }

    /// <summary>
    /// Synthesizes one chunk into <paramref name="destinationPath"/>, which the caller owns. A
    /// custom voice passes <paramref name="voiceCatalog"/>, the staged catalog directory the child
    /// reads its tensor through. Returns once the child exited cleanly and left a non-empty file;
    /// every other outcome throws, so a return is always a written chunk.
    /// </summary>
    public void Run(
        string voiceId, string text, string destinationPath, CancellationToken cancellation,
        string? voiceCatalog = null)
    {
        ChildLaunchSlot slot = NextSlot();
        string commandLine = PhononCommandLine.Arguments(
            Options, slot, voiceId, destinationPath, text, voiceCatalog);

        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child;
        WinProcess.ISuspendedChildResumer resume;
        try
        {
            child = WinProcess.StartSuspended(
                Options.Variant.ExecutablePath,
                commandLine,
                Options.Variant.RuntimeDirectory,
                WinProcess.MergedEnvironment(new Dictionary<string, string>(StringComparer.Ordinal)),
                Options.LaunchPlan.Attributes,
                slot,
                out resume);
        }
        catch (Exception ex) when (ex is Win32Exception or ChildLaunchException)
        {
            throw new TtsFailedException(
                $"Could not start {Options.Variant.ExecutableName}: {ex.Message}",
                TtsFailureKind.SpawnFailed, TtsFailureCategory.ProviderUnavailable);
        }

        var elapsed = Stopwatch.StartNew();
        Log.Debug(
            "Phonon child {WorkerEvent}: pid {ProcessId}, voice {VoiceId}, file {FileName}, executable {Executable}.",
            "spawn",
            child.ProcessId,
            voiceId,
            Path.GetFileName(destinationPath),
            Options.Variant.ExecutableName);

        bool readersDone = true;
        try
        {
            try
            {
                job.Assign(child.ProcessHandle);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // A child outside the job must never run, and a suspended child must never be
                // stranded: kill and reap it before the caller could ever see it.
                child.Kill();
                child.WaitForExit((int)KillReapLimit.TotalMilliseconds);
                throw new TtsFailedException(
                    $"Could not place {Options.Variant.ExecutableName} in its job object: {ex.Message}",
                    TtsFailureKind.JobAssignmentFailed, TtsFailureCategory.Synthesis);
            }
            resume.Resume();

            string standardError = WaitForExit(
                child, job, voiceId, destinationPath, cancellation, out readersDone);
            int exitCode = child.ExitCode;
            bool producedOutput = File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 0;
            if (exitCode == 0 && producedOutput)
            {
                LogStderrTail(child.ProcessId, standardError);
                return;
            }

            // Whatever a failed child left behind is discarded: the commit path must never measure a
            // partial file as audio.
            TtsFailureCategory category = PhononFailure.Classify(exitCode, standardError);
            TryDelete(destinationPath);
            throw new TtsFailedException(
                category == TtsFailureCategory.LocalOutput
                    ? $"{Options.Variant.ExecutableName} exited cleanly but wrote no audio to {destinationPath}."
                    : PhononFailure.ExitMessage(Options.Variant.ExecutableName, exitCode, standardError),
                TtsFailureKind.WorkerReported, category);
        }
        finally
        {
            resume.Dispose();
            LogExit(child, elapsed);
            if (readersDone)
                child.Dispose();
        }
    }

    /// <summary>
    /// Waits for the child, draining both pipes on their own threads so a chatty child never blocks
    /// on a full pipe, and returns the bounded stderr tail. On a post-exit drain timeout the job is
    /// terminated and the failure names the exit code and drain wait instead of returning truncated
    /// text silently.
    /// </summary>
    private string WaitForExit(
        WinProcess.StartedChild child,
        JobObject job,
        string voiceId,
        string destinationPath,
        CancellationToken cancellation,
        out bool readersDone)
    {
        readersDone = false;
        FileStream? stdoutStream = null;
        FileStream? stderrStream = null;
        Task? stdout = null;
        Task<string>? stderr = null;
        try
        {
            stderrStream = new FileStream(
                new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            stdoutStream = new FileStream(
                new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);
            stdout = Task.Run(() => DrainAndDiscard(stdoutStream));
            stderr = Task.Run(() => ReadBoundedTail(stderrStream, StderrTailChars));

            var elapsed = Stopwatch.StartNew();
            while (!child.WaitForExit(25))
            {
                if (cancellation.IsCancellationRequested)
                {
                    KillAndReap(child, destinationPath);
                    job.Terminate();
                    WaitForReadersAfterTermination(stdout, stderr);
                    throw new OperationCanceledException($"Synthesizing voice '{voiceId}' was cancelled.", cancellation);
                }
                if (elapsed.Elapsed > Options.Deadline)
                {
                    KillAndReap(child, destinationPath);
                    job.Terminate();
                    WaitForReadersAfterTermination(stdout, stderr);
                    throw new TtsFailedException(
                        PhononFailure.DeadlineMessage(Options, voiceId),
                        TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
                }
            }

            if (!WaitForReaders([stdout, stderr], ReaderDrainLimit))
            {
                int exitCode = child.ExitCode;
                job.Terminate();
                child.WaitForExit((int)KillReapLimit.TotalMilliseconds);
                TryDelete(destinationPath);
                WaitForReadersAfterTermination(stdout, stderr);
                throw new TtsFailedException(
                    $"{Options.Variant.ExecutableName} exited with code {exitCode}, but its output pipes did not drain within "
                    + $"{ReaderDrainLimit.TotalSeconds:0.###} s; the surviving child processes that held them were terminated.",
                    TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
            }

            ThrowIfReaderFaulted(stdout, "stdout");
            ThrowIfReaderFaulted(stderr, "stderr");
            // Only stderr can say why ptts failed. Its stdout holds INFO progress lines, one of which
            // names the tokenizer path; feeding that to the classifier would blame a voice for any
            // checkpoint failure, so stdout is drained and discarded.
            return stderr.IsCompletedSuccessfully ? stderr.Result.Trim() : "";
        }
        finally
        {
            // A stream is disposed only after its reader task stopped; disposing it under a blocked
            // synchronous read can corrupt that read.
            bool done = ReadersDone(stdout, stderr);
            readersDone = done;
            if (done)
            {
                stdoutStream?.Dispose();
                stderrStream?.Dispose();
            }
        }
    }

    /// <summary>
    /// The next slot of the plan, round-robin, so concurrent chunks fan out over the planned cores
    /// instead of all landing on the first one. Unsigned modulo keeps an overflowed counter inside
    /// the slot list instead of indexing it negative.
    /// </summary>
    private ChildLaunchSlot NextSlot()
    {
        IReadOnlyList<ChildLaunchSlot> slots = Options.LaunchPlan.Slots;
        int index = SlotIndex(Interlocked.Increment(ref _nextSlot), slots.Count);
        return slots[index];
    }

    internal static int SlotIndex(int sequence, int slotCount) =>
        (int)(unchecked((uint)sequence) % (uint)slotCount);

    private static void DrainAndDiscard(Stream stream)
    {
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        char[] buffer = new char[4096];
        while (reader.Read(buffer, 0, buffer.Length) > 0)
        {
        }
    }

    private static string ReadBoundedTail(Stream stream, int maxChars)
    {
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        var tail = new StringBuilder(maxChars);
        char[] buffer = new char[4096];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > maxChars * 2)
                tail.Remove(0, tail.Length - maxChars);
        }
        if (tail.Length > maxChars)
            tail.Remove(0, tail.Length - maxChars);
        return tail.ToString();
    }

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

    private static void WaitForReadersAfterTermination(params Task[] readers) =>
        _ = WaitForReaders(readers, KillReapLimit);

    private static bool ReadersDone(params Task?[] readers) =>
        readers.All(reader => reader is null || reader.IsCompleted);

    private void ThrowIfReaderFaulted(Task? reader, string streamName)
    {
        if (reader is null)
            return;
        if (reader.IsFaulted)
        {
            Exception cause = reader.Exception!.GetBaseException();
            throw new TtsFailedException(
                $"Could not read {streamName} from {Options.Variant.ExecutableName}: {cause.Message}",
                TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
        }
        if (reader.IsCanceled)
        {
            throw new TtsFailedException(
                $"Reading {streamName} from {Options.Variant.ExecutableName} stopped before it completed.",
                TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
        }
    }

    private static void LogExit(WinProcess.StartedChild child, Stopwatch elapsed)
    {
        if (child.WaitForExit(0))
        {
            Log.Debug(
                "Phonon child {WorkerEvent}: pid {ProcessId} exited with code {ExitCode} after {ElapsedMs} ms.",
                "exit",
                child.ProcessId,
                child.ExitCode,
                elapsed.ElapsedMilliseconds);
            return;
        }

        Log.Debug(
            "Phonon child {WorkerEvent}: pid {ProcessId} did not exit after {ElapsedMs} ms.",
            "exit",
            child.ProcessId,
            elapsed.ElapsedMilliseconds);
    }

    private static void LogStderrTail(int processId, string standardError)
    {
        if (standardError.Length == 0)
            return;
        Log.Debug(
            "Phonon child {WorkerEvent}: pid {ProcessId}, stderr tail: {StderrTail}.",
            "stderr-tail",
            processId,
            standardError.Length <= 2000 ? standardError : standardError[..2000] + "…");
    }

    private static void KillAndReap(WinProcess.StartedChild child, string destinationPath)
    {
        child.Kill();
        child.WaitForExit((int)KillReapLimit.TotalMilliseconds);
        TryDelete(destinationPath);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The caller owns the destination's folder and cleans it up; a file this run could not
            // delete is still a failure the caller already sees.
        }
    }
}
