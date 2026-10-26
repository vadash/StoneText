<#
.SYNOPSIS
    Parent-side Win32/P-Invoke interop types for the smoke harness (launcher and ghost
    desktop, and dialog windows), compiled once per harness process.
#>

$interopSource = @'
using System;
using System.Collections;
using System.Runtime.InteropServices;
using System.Text;

namespace StoneTextSmoke
{
    public static class Launcher
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public uint cb;
            public string lpReserved;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDesktop;
            public string lpTitle;
            public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr sa);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);

        public static IntPtr CreateDesktop(string name)
        {
            IntPtr handle = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0u, 0x10000000u, IntPtr.Zero);
            if (handle == IntPtr.Zero) throw new Exception("CreateDesktopW failed: " + Marshal.GetLastWin32Error());
            return handle;
        }

        public static void CloseDesktopHandle(IntPtr handle)
        {
            if (handle != IntPtr.Zero) CloseDesktop(handle);
        }

        // Returns long[2] = { process handle, process id }. Standard input is NUL; stdout/stderr
        // go to the given log files. The child inherits the caller's environment, which the
        // orchestrator poisons (DOTNET_ROOT etc.) before launching. The window is forced minimal
        // and non-activating.
        public static long[] StartOnDesktop(
            string desktopName, string exe, string arguments, string workingDirectory,
            string stdoutFile, string stderrFile)
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.bInheritHandle = true;
            IntPtr stdout = CreateFileRW(stdoutFile);
            IntPtr stderr = CreateFileRW(stderrFile);
            IntPtr stdinNull = CreateFileW("NUL", 0x80000000u, 3u, ref sa, 3u, 0u, IntPtr.Zero);

            STARTUPINFOW si = new STARTUPINFOW();
            si.cb = (uint)Marshal.SizeOf(typeof(STARTUPINFOW));
            // An empty desktop name means the caller's default desktop.
            si.lpDesktop = string.IsNullOrEmpty(desktopName) ? null : desktopName;
            si.dwFlags = 0x00000100u | 0x00000001u; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW
            si.wShowWindow = 4;                      // SW_SHOWNOACTIVATE (window lives on the ghost desktop)
            si.hStdInput = stdinNull;
            si.hStdOutput = stdout;
            si.hStdError = stderr;

            try
            {
                string commandLine = "\"" + exe + "\"" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments);
                PROCESS_INFORMATION pi;
                if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, true, 0x08000000u, IntPtr.Zero, workingDirectory, ref si, out pi))
                    throw new Exception("CreateProcessW failed for '" + exe + "': " + Marshal.GetLastWin32Error());
                CloseHandle(pi.hThread);
                return new long[] { pi.hProcess.ToInt64(), pi.dwProcessId };
            }
            finally
            {
                if (stdout != IntPtr.Zero) CloseHandle(stdout);
                if (stderr != IntPtr.Zero) CloseHandle(stderr);
                if (stdinNull != IntPtr.Zero) CloseHandle(stdinNull);
            }
        }

        private static IntPtr CreateFileRW(string path)
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.bInheritHandle = true;
            // CREATE_ALWAYS (2) restarts each run's log files, matching the wiped evidence dir.
            return CreateFileW(path, 0x40000000u, 1u, ref sa, 2u, 0u, IntPtr.Zero);
        }

        public static int? ExitCode(long handle)
        {
            uint code;
            if (!GetExitCodeProcess(new IntPtr(handle), out code)) return null;
            return code == 259u ? (int?)null : (int)code; // 259 = STILL_ACTIVE
        }

        public static void Kill(long handle)
        {
            TerminateProcess(new IntPtr(handle), 1u);
        }

        public static void Close(long handle)
        {
            CloseHandle(new IntPtr(handle));
        }
    }
}
'@

if (-not ('StoneTextSmoke.Launcher' -as [type])) {
    Add-Type -TypeDefinition $interopSource -Language CSharp
}
