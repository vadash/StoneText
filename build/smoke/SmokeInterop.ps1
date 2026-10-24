<#
.SYNOPSIS
    Parent-side Win32/P-Invoke interop types for the smoke harness (launcher and ghost
    desktop, AppContainer, and dialog windows), compiled once per harness process.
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

    /// <summary>
    /// Launches processes inside a no-capability AppContainer: the OS denies every socket by
    /// token, so "network blocked" is kernel enforcement for the whole spawned tree, not an
    /// offline-environment assumption. Profile creation is per-user contained state and is
    /// deleted again when the smoke finishes.
    /// </summary>
    public static class Container
    {
        // Mirror of the Launcher's private interop types: this class must stand alone.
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint creation, uint flags, IntPtr template);

        private static IntPtr CreateFileRW(string path)
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.bInheritHandle = true;
            return CreateFileW(path, 0x40000000u, 1u, ref sa, 2u, 0u, IntPtr.Zero);
        }

        // The AppContainer profile APIs are userenv exports (runtime-verified via GetProcAddress
        // on this OS family: user32 and advapi32 do not export them), despite the
        // advapi32-style names. The exports are undecorated, hence ExactSpelling.
        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CreateAppContainerProfile(string name, string displayName, string description, IntPtr capabilities, uint capabilityCount, out IntPtr sid);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint DeleteAppContainerProfile(string name);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ConvertSidToStringSidW(IntPtr sid, out IntPtr text);

        [StructLayout(LayoutKind.Sequential)]
        private struct STARTUPINFOEXW
        {
            public STARTUPINFOW StartupInfo;
            public IntPtr lpAttributeList;
        }

        // No capability SIDs: the container token denies socket creation for every process in
        // the spawned tree.
        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_CAPABILITIES
        {
            public IntPtr AppContainerSid;
            public IntPtr Capabilities;
            public uint CapabilityCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnValue);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory, IntPtr startupInfo, out PROCESS_INFORMATION processInformation);

        private static IntPtr PackageSid(string name)
        {
            IntPtr sid;
            uint status = DeriveAppContainerSidFromAppContainerName(name, out sid);
            if (status == 0) return sid;
            status = CreateAppContainerProfile(name, name, "StoneText smoke isolated tree (no network capability)", IntPtr.Zero, 0, out sid);
            if (status != 0) throw new Exception("could not create AppContainer profile '" + name + "': HRESULT 0x" + status.ToString("X8"));
            return sid;
        }

        // SID string in SDDL '*' form for icacls grants.
        public static string SidString(string name)
        {
            IntPtr sid = PackageSid(name);
            try
            {
                IntPtr text;
                if (ConvertSidToStringSidW(sid, out text) == 0)
                    throw new Exception("ConvertSidToStringSidW failed: " + Marshal.GetLastWin32Error());
                return Marshal.PtrToStringUni(text);
            }
            finally
            {
                LocalFree(sid);
            }
        }

        // Returns long[2] = { process handle, process id }. Creates the process directly with
        // PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES and no capability SIDs, so the OS derives
        // the no-network container token itself: socket creation is denied by the kernel for
        // every process in the spawned tree. This avoids the undocumented lowbox-token path
        // (NtCreateLowboxToken is not exported by ntdll on current Windows 11 builds).
        public static long[] StartInContainer(
            string containerName, string exe, string arguments, string workingDirectory,
            string stdoutFile, string stderrFile, string desktopName)
        {
            IntPtr sid = PackageSid(containerName);
            IntPtr attributeList = IntPtr.Zero;
            IntPtr capabilitiesPtr = IntPtr.Zero;
            IntPtr startupInfoPtr = IntPtr.Zero;
            try
            {
                var capabilities = new SECURITY_CAPABILITIES();
                capabilities.AppContainerSid = sid;
                capabilities.CapabilityCount = 0;

                IntPtr listSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
                attributeList = Marshal.AllocHGlobal((int)listSize);
                if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref listSize))
                    throw new Exception("InitializeProcThreadAttributeList failed: " + Marshal.GetLastWin32Error());
                capabilitiesPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(SECURITY_CAPABILITIES)));
                Marshal.StructureToPtr(capabilities, capabilitiesPtr, false);
                // 0x00020009 = PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES
                if (!UpdateProcThreadAttribute(attributeList, 0, (IntPtr)0x00020009, capabilitiesPtr,
                        (IntPtr)Marshal.SizeOf(typeof(SECURITY_CAPABILITIES)), IntPtr.Zero, IntPtr.Zero))
                    throw new Exception("UpdateProcThreadAttribute failed: " + Marshal.GetLastWin32Error());

                SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
                sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                sa.bInheritHandle = true;
                IntPtr stdout = CreateFileRW(stdoutFile);
                IntPtr stderr = CreateFileRW(stderrFile);
                IntPtr stdinNull = CreateFileW("NUL", 0x80000000u, 3u, ref sa, 3u, 0u, IntPtr.Zero);
                try
                {
                    var siEx = new STARTUPINFOEXW();
                    siEx.StartupInfo.cb = (uint)Marshal.SizeOf(typeof(STARTUPINFOEXW));
                    siEx.StartupInfo.lpDesktop = string.IsNullOrEmpty(desktopName) ? null : desktopName;
                    siEx.StartupInfo.dwFlags = 0x00000100u | 0x00000001u; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW
                    siEx.StartupInfo.wShowWindow = 4;                      // SW_SHOWNOACTIVATE
                    siEx.StartupInfo.hStdInput = stdinNull;
                    siEx.StartupInfo.hStdOutput = stdout;
                    siEx.StartupInfo.hStdError = stderr;
                    siEx.lpAttributeList = attributeList;
                    startupInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(STARTUPINFOEXW)));
                    Marshal.StructureToPtr(siEx, startupInfoPtr, false);

                    string commandLine = "\"" + exe + "\"" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments);
                    // CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT
                    PROCESS_INFORMATION pi;
                    if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, true, 0x08000000u | 0x00080000u, IntPtr.Zero, workingDirectory, startupInfoPtr, out pi))
                        throw new Exception("CreateProcessW failed for '" + exe + "': " + Marshal.GetLastWin32Error());
                    CloseHandle(pi.hThread);
                    return new long[] { pi.hProcess.ToInt64(), pi.dwProcessId };
                }
                finally
                {
                    CloseHandle(stdout);
                    CloseHandle(stderr);
                    CloseHandle(stdinNull);
                }
            }
            finally
            {
                if (startupInfoPtr != IntPtr.Zero) Marshal.FreeHGlobal(startupInfoPtr);
                if (attributeList != IntPtr.Zero)
                {
                    DeleteProcThreadAttributeList(attributeList);
                    Marshal.FreeHGlobal(attributeList);
                }
                if (capabilitiesPtr != IntPtr.Zero) Marshal.FreeHGlobal(capabilitiesPtr);
                LocalFree(sid);
            }
        }

        public static void DeleteProfile(string name)
        {
            DeleteAppContainerProfile(name);
        }
    }
}
'@

if (-not ('StoneTextSmoke.Launcher' -as [type])) {
    Add-Type -TypeDefinition $interopSource -Language CSharp
}
