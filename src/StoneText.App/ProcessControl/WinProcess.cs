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

    /// <summary>
    /// Starts the child suspended with the given environment; the caller must assign it to a job
    /// and then call <see cref="StartedChild.Resume"/> before any child code runs.
    /// </summary>
    public static StartedChild StartSuspended(
        string executable, string arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        out IDisposable resume)
    {
        var inheritable = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        CreatePipe(out IntPtr stdinRead, out IntPtr stdinWrite, ref inheritable, 0);
        CreatePipe(out IntPtr stdoutRead, out IntPtr stdoutWrite, ref inheritable, 0);
        CreatePipe(out IntPtr stderrRead, out IntPtr stderrWrite, ref inheritable, 0);

        // Only the child's ends are inheritable; the parent's ends stay private.
        SetHandleInformation(stdinWrite, HandleFlagInherit, 0);
        SetHandleInformation(stdoutRead, HandleFlagInherit, 0);
        SetHandleInformation(stderrRead, HandleFlagInherit, 0);

        var startup = new STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
            dwFlags = StartfUseStdHandles,
            hStdInput = stdinRead,
            hStdOutput = stdoutWrite,
            hStdError = stderrWrite,
        };

        IntPtr environmentBlock = BuildEnvironmentBlock(environment);
        try
        {
            if (!CreateProcessW(
                    executable,
                    $"\"{executable}\" {arguments}".TrimEnd(),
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
                    Marshal.GetLastWin32Error(), $"Could not start worker process '{executable}'.");
            }

            var child = new StartedChild(info.hProcess, info.hThread, stdinWrite, stdoutRead, stderrRead)
            {
                ProcessId = info.dwProcessId,
            };
            try
            {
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
                return child;
            }
            catch
            {
                child.Dispose();
                throw;
            }
        }
        finally
        {
            CloseHandle(stdinRead);
            CloseHandle(stdoutWrite);
            CloseHandle(stderrWrite);
            Marshal.FreeHGlobal(environmentBlock);
        }
    }

    private sealed class ThreadResumer : IDisposable
    {
        private IntPtr _thread;

        internal ThreadResumer(IntPtr thread) => _thread = thread;

        public void Dispose()
        {
            if (_thread != IntPtr.Zero)
            {
                ResumeThread(_thread);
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
