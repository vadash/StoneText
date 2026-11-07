using System.Runtime.InteropServices;

namespace StoneText.App.ProcessControl;

/// <summary>
/// Windows child-process creation with redirected pipes for the worker IPC: the child starts
/// suspended with the job already assignable, inherits exactly one end of each pipe, and resumes
/// only after the caller assigns it to its owning job, so no child work can run outside the job.
/// </summary>
public static class WinProcess
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint HandleFlagInherit = 0x00000001;

    /// <summary>
    /// One spawn at a time. Handle inheritance is process-wide, so a child created while another
    /// spawn's pipe ends are still inheritable inherits them: a dead worker then never yields EOF,
    /// and the next Dispose blocks forever in CloseHandle behind that pending read.
    /// </summary>
    private static readonly object SpawnGate = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public uint cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out IntPtr readPipe, out IntPtr writePipe, ref SECURITY_ATTRIBUTES attributes, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string? applicationName,
        string commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string? currentDirectory,
        ref STARTUPINFOW startupInfo,
        out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint desiredAccess, bool inheritHandle, uint options);

    /// <summary>A started child with the parent's ends of its three pipes.</summary>
    public sealed class StartedChild : IDisposable
    {
        private const int WaitObject0 = 0;
        private const int WaitTimeout = 0x102;

        private readonly IntPtr _processHandle;
        private readonly IntPtr _threadHandle;
        private readonly IntPtr _stdinWrite;
        private readonly IntPtr _stdoutRead;
        private readonly IntPtr _stderrRead;
        private bool _disposed;

        internal StartedChild(IntPtr process, IntPtr thread, IntPtr stdinWrite, IntPtr stdoutRead, IntPtr stderrRead)
        {
            _processHandle = process;
            _threadHandle = thread;
            _stdinWrite = stdinWrite;
            _stdoutRead = stdoutRead;
            _stderrRead = stderrRead;
        }

        public int ProcessId { get; internal set; }

        public IntPtr StdoutReadHandle => _stdoutRead;

        public IntPtr StderrReadHandle => _stderrRead;

        public IntPtr ProcessHandle => _processHandle;

        /// <summary>Writes one protocol line to the child's stdin; the child sees a newline.</summary>
        public void WriteStdinLine(string line)
        {
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(line + "\n");
            if (!WriteFile(_stdinWrite, payload, (uint)payload.Length, out uint written, IntPtr.Zero) || written != payload.Length)
                throw new System.IO.IOException($"Writing to worker stdin failed: {Marshal.GetLastWin32Error()}");
        }

        public bool WaitForExit(int milliseconds)
        {
            return WaitForSingleObject(_processHandle, milliseconds) == WaitObject0;
        }

        public int ExitCode
        {
            get
            {
                GetExitCodeProcess(_processHandle, out uint code);
                return unchecked((int)code);
            }
        }

        public void Kill()
        {
            TerminateProcess(_processHandle, unchecked((uint)-1));
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr file, byte[] buffer, uint length, out uint written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, int milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            foreach (IntPtr handle in new[] { _processHandle, _threadHandle, _stdinWrite, _stdoutRead, _stderrRead })
            {
                if (handle != IntPtr.Zero)
                    CloseHandle(handle);
            }
        }
    }

    /// <summary>Duplicated child-thread handle: Resume starts the suspended child, Dispose
    /// releases the handle without ever resuming it.</summary>
    public interface ISuspendedChildResumer : IDisposable
    {
        /// <summary>Resumes the suspended child and releases the duplicated handle.</summary>
        void Resume();
    }

    /// <summary>
    /// Starts the child suspended with the given environment and scheduling class; the caller must
    /// assign it to a job and then call <see cref="ISuspendedChildResumer.Resume"/> before any
    /// child code runs. Every failure path closes all pipe handles, terminates the child, and
    /// throws a typed Win32Exception naming the failed step; a scheduling class the child did not
    /// actually get is a <see cref="ChildLaunchException"/> and the child never resumes.
    /// </summary>
    public static StartedChild StartSuspended(
        string executable, string arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        ChildLaunchAttributes attributes,
        out ISuspendedChildResumer resume)
    {
        return StartSuspended(
            executable, arguments, workingDirectory, environment, attributes, new ChildLaunchSlot(0, 0), out resume);
    }

    /// <summary>
    /// Starts the child suspended at the given scheduling class and pinned to the planned slot;
    /// the caller must assign it to a job and then call <see cref="ISuspendedChildResumer.Resume"/>
    /// before any child code runs. The affinity is set and read back while the child is still
    /// suspended, so a pin the OS refused fails the launch with the same kill-and-reap path as a
    /// refused scheduling class. A slot with a zero mask leaves the child unpinned. Spawning runs
    /// under the process-wide gate, so two concurrent launches never inherit each other's pipes.
    /// </summary>
    public static StartedChild StartSuspended(
        string executable, string arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        ChildLaunchAttributes attributes,
        ChildLaunchSlot slot,
        out ISuspendedChildResumer resume)
    {
        lock (SpawnGate)
        {
            return StartSuspendedCore(
                executable, arguments, workingDirectory, environment, attributes, slot, out resume);
        }
    }

    /// <summary>The spawn body; every caller holds <see cref="SpawnGate"/>.</summary>
    private static StartedChild StartSuspendedCore(
        string executable, string arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        ChildLaunchAttributes attributes,
        ChildLaunchSlot slot,
        out ISuspendedChildResumer resume)
    {
        resume = null!;
        var inheritable = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        IntPtr stdinRead = IntPtr.Zero, stdinWrite = IntPtr.Zero;
        IntPtr stdoutRead = IntPtr.Zero, stdoutWrite = IntPtr.Zero;
        IntPtr stderrRead = IntPtr.Zero, stderrWrite = IntPtr.Zero;
        IntPtr environmentBlock = IntPtr.Zero;
        StartedChild? child = null;
        try
        {
            if (!CreatePipe(out stdinRead, out stdinWrite, ref inheritable, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not create the worker stdin pipe.");
            if (!CreatePipe(out stdoutRead, out stdoutWrite, ref inheritable, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not create the worker stdout pipe.");
            if (!CreatePipe(out stderrRead, out stderrWrite, ref inheritable, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not create the worker stderr pipe.");

            // Only the child's ends are inheritable; the parent's ends stay private.
            if (!SetHandleInformation(stdinWrite, HandleFlagInherit, 0)
                || !SetHandleInformation(stdoutRead, HandleFlagInherit, 0)
                || !SetHandleInformation(stderrRead, HandleFlagInherit, 0))
            {
                throw new System.ComponentModel.Win32Exception(
                    Marshal.GetLastWin32Error(), "Could not keep the parent ends of the worker pipes private.");
            }

            var startup = new STARTUPINFOW
            {
                cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
                dwFlags = StartfUseStdHandles,
                hStdInput = stdinRead,
                hStdOutput = stdoutWrite,
                hStdError = stderrWrite,
            };

            environmentBlock = BuildEnvironmentBlock(environment);
            string commandLine = $"\"{executable}\" {arguments}".TrimEnd();
            if (!CreateProcessW(
                    executable,
                    commandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    inheritHandles: true,
                    CreateSuspended | CreateUnicodeEnvironment | CreateNoWindow,
                    environmentBlock,
                    workingDirectory,
                    ref startup,
                    out PROCESS_INFORMATION info))
            {
                throw new System.ComponentModel.Win32Exception(
                    Marshal.GetLastWin32Error(), StartFailureMessage(executable, commandLine));
            }

            child = new StartedChild(info.hProcess, info.hThread, stdinWrite, stdoutRead, stderrRead)
            {
                ProcessId = info.dwProcessId,
            };
            // Still suspended: the child's CPU class and IO priority are applied and read back
            // now, so a launch the OS did not honour fails here — with the finally below killing
            // the suspended child — instead of running at whatever class it inherited.
            ChildPriority.Apply(child.ProcessHandle, attributes, executable);
            // The affinity follows the scheduling class: the planned slot names the processors
            // this child owns, and a pin the OS refused fails the launch here too, while the
            // child is still suspended.
            ChildAffinity.Apply(child.ProcessHandle, slot.AffinityMask, executable);
            // The resumer gets its own duplicated handle: two objects must never hold the
            // same handle value, or one Dispose closes a value the OS has since handed to
            // an unrelated pipe and breaks that pipe's child.
            if (!DuplicateHandle(GetCurrentProcess(), info.hThread, GetCurrentProcess(), out IntPtr resumeThread,
                    0, inheritHandle: false, 2 /* DUPLICATE_SAME_ACCESS */))
            {
                throw new System.ComponentModel.Win32Exception(
                    Marshal.GetLastWin32Error(), "Could not duplicate the worker thread handle.");
            }
            resume = new ThreadResumer(resumeThread);

            // The child owns its inherited pipe ends now: close the parent's copies. If they
            // leak, a dead worker never yields EOF on stdout/stderr, the pending synchronous
            // reads never complete, and Dispose blocks forever inside CloseHandle behind that
            // in-flight I/O (observed as a hung cancel test with an idle testhost).
            CloseHandle(stdinRead);
            CloseHandle(stdoutWrite);
            CloseHandle(stderrWrite);
            // Success: handle ownership moved to StartedChild and the resumer.
            stdinRead = stdinWrite = stdoutRead = stdoutWrite = stderrRead = stderrWrite = IntPtr.Zero;
            return child;
        }
        finally
        {
            if (child is null)
            {
                // Spawn failed before the child object existed: close every pipe end, parent
                // and child sides, so no handle leaks.
                foreach (IntPtr handle in new[] { stdinRead, stdinWrite, stdoutRead, stdoutWrite, stderrRead, stderrWrite })
                {
                    if (handle != IntPtr.Zero)
                        CloseHandle(handle);
                }
            }
            else if (resume is null)
            {
                // The resumer could not be created: the child is still suspended, so terminate
                // and reap it BEFORE any handle closes, because after Dispose there is no handle
                // left to kill it with and a live suspended process would be stranded forever.
                // It never resumes: a child outside its job must not run.
                child.Kill();
                child.WaitForExit(5_000);
                child.Dispose();
                CloseHandle(stdinRead);
                CloseHandle(stdoutWrite);
                CloseHandle(stderrWrite);
            }
            if (environmentBlock != IntPtr.Zero)
                Marshal.FreeHGlobal(environmentBlock);
        }
    }

    internal static string StartFailureMessage(string executable, string commandLine)
    {
        if (commandLine.Length >= 30000)
            return $"Could not start worker process '{executable}'. The command line is {commandLine.Length} characters; Windows caps one process command line at 32767.";
        return $"Could not start worker process '{executable}'.";
    }

    private sealed class ThreadResumer : ISuspendedChildResumer
    {
        private IntPtr _thread;

        internal ThreadResumer(IntPtr thread) => _thread = thread;

        public void Resume()
        {
            if (_thread != IntPtr.Zero)
            {
                // A resume that fails leaves the child suspended, so the caller must see it
                // instead of a process that silently never runs. The handle is closed either
                // way; ReleaseHandle is the one place that owns that.
                uint resumed = ResumeThread(_thread);
                CloseHandle(_thread);
                _thread = IntPtr.Zero;
                if (resumed == uint.MaxValue)
                {
                    throw new System.ComponentModel.Win32Exception(
                        Marshal.GetLastWin32Error(), "Could not resume the suspended child process.");
                }
            }
        }

        /// <summary>Releases the duplicated handle WITHOUT resuming: a failed job assignment
        /// must never let the child run outside its job.</summary>
        public void Dispose()
        {
            if (_thread != IntPtr.Zero)
            {
                CloseHandle(_thread);
                _thread = IntPtr.Zero;
            }
        }
    }

    private static IntPtr BuildEnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var text = new System.Text.StringBuilder();
        foreach (KeyValuePair<string, string> pair in environment)
            text.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        text.Append('\0');
        var block = Marshal.AllocHGlobal(text.Length * 2);
        Marshal.Copy(text.ToString().ToCharArray(), 0, block, text.Length);
        return block;
    }

    /// <summary>The full child environment: the caller's own environment with these overrides.</summary>
    public static IReadOnlyDictionary<string, string> MergedEnvironment(IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            merged[(string)entry.Key] = (string)entry.Value!;
        foreach (KeyValuePair<string, string> pair in overrides)
            merged[pair.Key] = pair.Value;
        return merged;
    }
}
