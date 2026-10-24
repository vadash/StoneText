<#
.SYNOPSIS
    Real-application smoke scenarios for StoneText, run entirely on an isolated Windows desktop.

.DESCRIPTION
    Bootstrap scenarios (ConfigFailure, SecondCopy, CrashRelease) run entirely on a throwaway
    desktop. The import scenario must render WPF and open the OS file picker, which need an
    interactive desktop, so its window lives on the caller's default desktop; it never takes
    focus (the launcher uses SW_SHOWNOACTIVATE and a background process cannot seize the
    foreground), and the run fails if any smoke process ends up owning the user's foreground
    window, sampled before and after. Evidence (JSON, screenshots, logs) is written under
    .work/scratch/smoke/evidence.

    Scenarios: ConfigFailure, SecondCopy, CrashRelease, ImportInteraction,
    ContainerProbe, BookAnalysis, AnalysisAssets, AnalysisInterrupt, EdgePreview,
    CastingManual, CastingAutomatic, or All (ContainerProbe excluded; opt-in).
    EdgePreview is opt-in like ContainerProbe: it drives the real Edge TTS service (catalog
    fetch, audible MP3 previews of the fixed preview sentence, real synthesis cancellation)
    through the staged runtime/edge worker bundle and needs internet plus an audio output
    device. It records, with honest evidence fields: catalog voice count and source revision
    (through the app's real refresh and a direct worker-protocol probe), playback started via
    the WASAPI per-session peak meter of the app process, cancellation and the close-before-
    delete file release observed in the conversion's preview folder, PCM WAV playback through
    the same MediaPlayer class hosted by the smoke, and the committed 24 kHz/96 kbps mono MP3
    output probed by MP3 frame-walk arithmetic (the repo stages no pinned ffprobe; bundled
    FFmpeg arrives with the Opus export slice).
    Analysis scenarios run the published app with its staged worker bundle on a relocated
    (spaces + non-ASCII) application path, with the current directory elsewhere, over a
    representative public-domain book (tome 1 of Project Gutenberg #11, minutes-scale on the
    big model). BookAnalysis also drives the real WPF review controls once the result
    stabilizes: it selects one row, renames it through the name editor (ValuePattern), merges
    the two top-ranked rows through the selection checkboxes, and records before/after row
    state, alias unions, ranks, action gating, screenshots, and the worker-stayed-exited proof.
    CastingManual (opt-in by name, like EdgePreview, because its real BookNLP analysis makes
    it minutes-scale) drives the manual casting screen end to end: import, real offline
    analysis, review merge, catalog refresh, narrator/unknown-speaker/character assignments,
    the reserved-voice refusal, accent-filter toggling with out-of-filter retention, the
    casting preference editor, and the outage path (stale notice, blocked readiness, retained
    choices) followed by recovery to "The cast is ready.". Its catalog is NOT the live Edge
    service: the app has no provider override seam, so the scenario stages the deterministic
    fixture worker (tests/fixtures/workers/edge_fixture_worker.py) over the bundle's
    workers/edge/worker.py in its own app copy and dispatches catalog-ok / catalog-outage
    through a per-spawn control file. The substitution is recorded in the evidence.
    CastingAutomatic (opt-in by name like CastingManual) drives the same fixture-staged
    casting screen through the engine's automatic pass over a tiny engineered two-character
    dialogue: the standing fill-count text, a fully automatic vector under the default accent
    filter, a deliberately blocked pass (Other-only accents plus a Male preference, all three
    remedies named), the restore to the wide pool, narrator takeover of an automatically held
    voice (the holder relocates immediately, every other row keeps its voice), and a recast
    that keeps manual choices fixed and repeats identically.
    The worker runs the production offline path (HF_HUB_OFFLINE=1 et al.); the
    kernel-enforced network-block proof (no-capability AppContainer) is the opt-in
    ContainerProbe scenario, which needs elevated traverse grants on this repo layout (see
    AGENTS.md, "AppContainer network-block").
    App launches run with DOTNET_ROOT poisoned and DOTNET_MULTILEVEL_LOOKUP=0, proving the
    self-contained bundle starts from its bundled runtime only.

    Registry audit: neither this script nor the application reads or writes the registry. The
    ImportInteraction scenario opens the real OS file picker on the active desktop; the Windows
    shell itself maintains its per-user Open/Save dialog MRU (Explorer ComDlg32 keys under HKCU)
    for every application that shows such a dialog. That is shell-owned user state written by the
    OS dialog component, not an application or tooling registry change.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario All
#>
[CmdletBinding()]
param(
    [ValidateSet('ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction',
        'ContainerProbe', 'BookAnalysis', 'AnalysisAssets', 'AnalysisInterrupt', 'EdgePreview', 'CastingManual', 'CastingAutomatic', 'All')]
    [string]$Scenario = 'All',
    [string]$PublishDir,
    [string]$SmokeRoot,
    [switch]$Worker,
    [string]$WorkerJson
)

$ErrorActionPreference = 'Stop'

# The harness sets every tool environment variable before anything runs, creates the scratch
# layout, and loads the one bounded process runner. Its temp dir is already redirected when the
# Add-Type block below compiles C# through csc.exe, and every child started later inherits it;
# worker mode re-runs this whole script, so the worker's own Add-Type calls are contained too.
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'BuildHarness.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'smoke'
$repo = $paths.Repo
if (-not $PublishDir) { $PublishDir = Join-Path $paths.ScratchRelease 'StoneText-win-x64' }
if (-not $SmokeRoot) { $SmokeRoot = $paths.ScratchSmoke }
$evidenceDir = Join-Path $SmokeRoot 'evidence'
$smokeTemp = $paths.Temp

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

function Read-Log {
    param([string]$Path)
    if (Test-Path $Path) {
        $content = Get-Content $Path -Raw -ErrorAction SilentlyContinue
        if ($null -eq $content) { return '' }
        return $content.Trim()
    }
    return ''
}

function Test-LockHeld {
    param([string]$DataRoot)
    try {
        $stream = [System.IO.File]::Open((Join-Path $DataRoot '.stonetext.lock'), 'Open', 'ReadWrite', 'None')
        $stream.Dispose()
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        return $true
    }
}

$runtimeIsolation = @{
    'DOTNET_ROOT' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_ROOT_X86' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_MULTILEVEL_LOOKUP' = '0'
}

function Write-AppConfig {
    param([string]$AppDir, [string]$DataRoot)
    @"
{
  "schema_version": 1,
  "data_root": "$($DataRoot.Replace('\', '/'))",
  "edge": { "concurrency": 2 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }
}
"@ | Set-Content -Path (Join-Path $AppDir 'config.json') -Encoding UTF8
}

function Start-StoneText {
    param([string]$DesktopName, [string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$Arguments = '', [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
        $DesktopName,
        (Join-Path $AppDir 'StoneText.exe'),
        $Arguments,
        $WorkingDirectory,
        (Join-Path $evidenceDir "$Tag.stdout.log"),
        (Join-Path $evidenceDir "$Tag.stderr.log"))
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Stop-App {
    param([hashtable]$App)
    [StoneTextSmoke.Launcher]::Kill($App.Handle)
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while ([DateTime]::UtcNow -lt $deadline -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($App.Handle)) {
        Start-Sleep -Milliseconds 200
    }
    [StoneTextSmoke.Launcher]::Close($App.Handle)
}

function Wait-Exit {
    param([hashtable]$App, [int]$TimeoutSeconds)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $code = [StoneTextSmoke.Launcher]::ExitCode($App.Handle)
        if ($null -ne $code) { return $code }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function New-FixtureEpub {
    param([string]$Path)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $Path) { Remove-Item $Path -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($Path, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $addEntry = {
            param([string]$Name, [string]$Content)
            $entry = $zip.CreateEntry($Name)
            $writer = New-Object System.IO.StreamWriter($entry.Open())
            $writer.Write($Content)
            $writer.Dispose()
        }
        & $addEntry 'mimetype' 'application/epub+zip'
        & $addEntry 'META-INF/container.xml' '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
        $items = ''
        foreach ($index in 1..12) {
            $id = 'itemch{0:d2}xhtml' -f $index
            $href = 'Text/ch{0:d2}.xhtml' -f $index
            $items += "<item id=`"$id`" href=`"$href`" media-type=`"application/xhtml+xml`"/>"
        }
        $refs = ''
        foreach ($index in 12..1) {
            $id = 'itemch{0:d2}xhtml' -f $index
            $refs += "<itemref idref=`"$id`"/>"
        }
        & $addEntry 'OEBPS/content.opf' "<?xml version=`"1.0`" encoding=`"utf-8`"?><package xmlns=`"http://www.idpf.org/2007/opf`" version=`"3.0`" unique-identifier=`"bookid`"><metadata xmlns:dc=`"http://purl.org/dc/elements/1.1/`"><dc:identifier id=`"bookid`">urn:uuid:00000000-0000-0000-0000-000000000002</dc:identifier><dc:title>Smoke Fixture</dc:title><dc:language>en</dc:language></metadata><manifest>$items<item id=`"ncx`" href=`"toc.ncx`" media-type=`"application/x-dtbncx+xml`"/></manifest><spine toc=`"ncx`">$refs</spine></package>"
        foreach ($index in 1..12) {
            $name = 'OEBPS/Text/ch{0:d2}.xhtml' -f $index
            & $addEntry $name "<?xml version=`"1.0`" encoding=`"utf-8`"?><html xmlns=`"http://www.w3.org/1999/xhtml`"><head><title>Ignored Title</title></head><body><h1>Ignored Heading</h1><p>Chapter $index body text.</p></body></html>"
        }
    } finally {
        $zip.Dispose()
    }
}

# ---------------- Contained-network analysis helpers. ----------------

# Mechanism: a no-capability AppContainer. Any process in the container gets a kernel token
# without network capability SIDs, so outbound socket connections fail with WSAEACCES — enforced
# by the OS network stack for that process tree, not by an environment variable, proxy, or
# firewall rule. The profile is per-user state created for the smoke and deleted afterwards.

$script:containerName = 'stonetext.smoke.netblock'

$socketProbeSource = @'
import json, os, socket, sys

mode = sys.argv[1]
results = {"mode": mode, "pid": os.getpid(), "probes": []}


def probe(name, action):
    try:
        action()
        results["probes"].append({"probe": name, "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": name,
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })


def raw_ip():
    sock = socket.socket()
    sock.settimeout(8)
    sock.connect(("8.8.8.8", 53))
    sock.close()


def by_name():
    sock = socket.create_connection(("huggingface.co", 443), timeout=8)
    sock.close()


probe("tcp-8.8.8.8:53 (raw IP, no DNS)", raw_ip)
probe("tcp-huggingface.co:443", by_name)

if mode == "in":
    # The real library request path BookNLP would take if it tried to fetch anything.
    for name in ("HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "HF_DATASETS_OFFLINE"):
        os.environ.pop(name, None)
    try:
        from huggingface_hub import hf_hub_download
        hf_hub_download("hf-internal-testing/tiny-random-bert", "config.json")
        results["probes"].append({"probe": "hf_hub_download(config.json)", "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })
    except Exception as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })

print(json.dumps(results))
'@

$versionsProbeSource = @'
import json, sys
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
    "torch_default_num_threads": torch.get_num_threads(),
}
print(json.dumps(info))
'@

# Mirrors workers/booknlp/worker.py apply_thread_policy(): env exists before torch loads,
# intra-op 4 and inter-op 1 are set before any model work.
$policyProbeSource = @'
import json, os
for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
    os.environ.setdefault(name, "4")
import torch
torch.set_num_threads(4)
torch.set_num_interop_threads(1)
info = {
    "env": {name: os.environ.get(name) for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS")},
    "parallel_info": torch.__config__.parallel_info(),
}
print(json.dumps(info))
'@

function Invoke-RuntimeProbe {
    param([string]$RuntimeDir, [string]$Script, [string]$ScriptName, [hashtable]$Environment = @{})
    $probeFile = Join-Path $smokeTemp "probe-$ScriptName-$PID.py"
    Set-Content -Path $probeFile -Value $Script -Encoding UTF8
    foreach ($key in $Environment.Keys) { Set-Item -Path "env:$key" -Value $Environment[$key] }
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $RuntimeDir 'python.exe') `
            -ArgumentList @($probeFile) -DeadlineSeconds 600 `
            -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        if ($result.ExitCode -ne 0 -or -not $result.StdOut) {
            throw "runtime probe '$ScriptName' failed (exit $($result.ExitCode)): $(Read-Log "$probeFile.err")"
        }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
        return ($lastLine | ConvertFrom-Json)
    } finally {
        foreach ($key in $Environment.Keys) { Remove-Item "env:$key" -ErrorAction SilentlyContinue }
    }
}

function Invoke-SocketProbe {
    # in: inside the no-capability AppContainer (denied). out: caller context (control).
    param([string]$AppDir, [string]$Mode)
    $runtime = Join-Path $AppDir 'runtime/booknlp'
    $probeFile = Join-Path $smokeTemp "socket-probe-$Mode-$PID.py"
    Set-Content -Path $probeFile -Value $socketProbeSource -Encoding UTF8
    $lastLine = $null
    if ($Mode -eq 'out') {
        $env:HF_HOME = Join-Path $SmokeRoot 'cache/hf-control'
        try {
            $result = Invoke-TreeProcess -FilePath (Join-Path $runtime 'python.exe') `
                -ArgumentList @($probeFile, 'out') -DeadlineSeconds 600 `
                -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        } finally {
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        if ($result.ExitCode -ne 0) { throw "socket probe out failed: $(Read-Log "$probeFile.err")" }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
    } else {
        # The containerized interpreter inherits this environment: point its HF cache inside the
        # granted smoke temp so a denial can only come from the network block, never from a
        # missing write location.
        $env:HF_HOME = Join-Path $smokeTemp "hf-in-$PID"
        New-Item -ItemType Directory -Force -Path $env:HF_HOME | Out-Null
        $handles = [StoneTextSmoke.Container]::StartInContainer(
            $script:containerName,
            (Join-Path $runtime 'python.exe'),
            "`"$probeFile`" in",
            $SmokeRoot,
            "$probeFile.out.log", "$probeFile.err.log", '')
        try {
            $deadline = [DateTime]::UtcNow.AddSeconds(120)
            while ([DateTime]::UtcNow -lt $deadline -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($handles[0])) {
                Start-Sleep -Milliseconds 500
            }
            $exitCode = [StoneTextSmoke.Launcher]::ExitCode($handles[0])
            if ($null -eq $exitCode) {
                # Deadline expired: the owned containerized probe is terminated and reaped BEFORE
                # its handle closes, and the timeout is a named failure, never a result.
                [StoneTextSmoke.Launcher]::Kill($handles[0])
                $reapDeadline = [DateTime]::UtcNow.AddSeconds(10)
                while ([DateTime]::UtcNow -lt $reapDeadline -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($handles[0])) {
                    Start-Sleep -Milliseconds 200
                }
                throw 'in-container socket probe exceeded its 120s deadline and was terminated.'
            }
            if ($exitCode -ne 0) { throw "socket probe in failed (exit $exitCode): $(Read-Log "$probeFile.err.log")" }
        } finally {
            [StoneTextSmoke.Launcher]::Close($handles[0])
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        $lines = @(Get-Content "$probeFile.out.log" -ErrorAction SilentlyContinue)
        if (-not $lines) { throw "in-container socket probe produced no output: $(Read-Log "$probeFile.err.log")" }
        $lastLine = $lines | Select-Object -Last 1
    }
    return ($lastLine | ConvertFrom-Json)
}

function Grant-ContainerAccess {
    param([string]$Sid, [string[]]$Paths)
    foreach ($path in $Paths) {
        $result = Invoke-TreeProcess -FilePath 'icacls.exe' `
            -ArgumentList @($path, '/grant', "*${Sid}:(OI)(CI)M") -DeadlineSeconds 120
        if ($result.ExitCode -ne 0) {
            $detail = (($result.StdOut, $result.StdErr) -join ' ').Trim()
            throw "icacls grant failed for ${path}: $detail"
        }
    }
}

function Start-StoneTextInContainer {
    param([string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    $handles = [StoneTextSmoke.Container]::StartInContainer(
        $script:containerName,
        (Join-Path $AppDir 'StoneText.exe'),
        '',
        $WorkingDirectory,
        (Join-Path $evidenceDir "$Tag.stdout.log"),
        (Join-Path $evidenceDir "$Tag.stderr.log"), '')
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

# The representative book: Project Gutenberg #11, Alice's Adventures in Wonderland (public
# domain), pinned by SHA-256. The analysis smoke runs tome 1 (chapters 1-2, ~4.3k words of real
# dialogue) so the big-model run stays under ten minutes; the source is still validated whole.
$script:wholeBook = @{
    url = 'https://www.gutenberg.org/cache/epub/11/pg11.txt'
    title = "Alice's Adventures in Wonderland"
    sha256 = '01b38ea4c710a84bc18d0bd41271a5a1a92b94e97b2812f4dece97d4a694725e'
    bytes = 174311
    sourceChapters = 12
    tomeChapters = 2
}

function New-WholeBookEpub {
    param([string]$BookDir, [string]$LaunchDir)
    New-Item -ItemType Directory -Force -Path $BookDir, $LaunchDir | Out-Null
    $textFile = Join-Path $BookDir 'alice-pg11.txt'
    if (-not (Test-Path $textFile)) {
        # --max-time is the supplementary in-tool limit; the shared runner owns the hard deadline.
        $curl = Invoke-TreeProcess -FilePath 'curl.exe' `
            -ArgumentList @('-L', '--fail', '--silent', '--show-error', '--max-time', '300', '-o', "$textFile.part", $script:wholeBook.url) `
            -WorkingDirectory $BookDir -DeadlineSeconds 330
        if ($curl.ExitCode -ne 0) { throw "whole-book source download failed with curl exit $($curl.ExitCode)." }
        Move-Item "$textFile.part" $textFile
    }
    $hash = Get-BuildSha256 $textFile
    if ($hash -ne $script:wholeBook.sha256) {
        throw "whole-book source hash mismatch: got $hash, pinned $($script:wholeBook.sha256)."
    }
    if ((Get-Item $textFile).Length -ne $script:wholeBook.bytes) {
        throw "whole-book source size mismatch."
    }

    $text = [System.IO.File]::ReadAllText($textFile)
    $start = $text.IndexOf('*** START OF THE PROJECT GUTENBERG EBOOK')
    $end = $text.IndexOf('*** END OF THE PROJECT GUTENBERG EBOOK')
    if ($start -lt 0 -or $end -lt 0) { throw 'whole-book source lacks the Gutenberg markers.' }
    $text = $text.Substring($start, $end - $start)
    # $text is now the truncated body: chapter indices are relative to it, so the final
    # chapter's end is the body length, not the (pre-truncation) END-marker index.
    $end = $text.Length
    $matches = [regex]::Matches($text, '(?m)^CHAPTER\s+[IVXLC]+\.\s*$')
    if ($matches.Count -ne $script:wholeBook.sourceChapters) {
        throw "expected $($script:wholeBook.sourceChapters) chapter headers, found $($matches.Count)."
    }

    $chapterTexts = @()
    for ($index = 0; $index -lt $matches.Count; $index++) {
        $chapterStart = $matches[$index].Index + $matches[$index].Length
        $chapterEnd = if ($index -lt $matches.Count - 1) { $matches[$index + 1].Index } else { $end }
        # Skip the header line and the chapter title: the paragraph list is the chapter body.
        $body = $text.Substring($chapterStart, $chapterEnd - $chapterStart).Trim()
        $body = $body -replace '(?s)^[^\r\n]*\r?\n', ''  # drop the title line under the header
        $chapterTexts += $body.Trim()
    }

    # Tome 1: the first $tomeChapters chapters are the analysis payload, minutes-scale on the
    # big model. The tome boundary is recorded in the evidence.
    $chapterTexts = $chapterTexts[0..($script:wholeBook.tomeChapters - 1)]

    $epubPath = Join-Path $LaunchDir 'alice-tome1.epub'
    New-EpubFromChapters -EpubPath $epubPath -Title 'Alice''s Adventures in Wonderland' `
        -Identifier 'urn:uuid:c64a5eba-2f70-4f42-a3e1-alice0000011' -ChapterBodies $chapterTexts
    return [ordered]@{
        source = $script:wholeBook.url
        title = $script:wholeBook.title
        provenance = 'Project Gutenberg ebook #11, public domain; source validated whole, analysis payload is tome 1'
        tome = "chapters 1-$($script:wholeBook.tomeChapters) (minutes-scale analysis run)"
        sourceChapters = $script:wholeBook.sourceChapters
        sourceSha256 = $script:wholeBook.sha256
        sourceBytes = $script:wholeBook.bytes
        chapters = $chapterTexts.Count
        words = ([regex]::Matches(($chapterTexts -join ' '), '\S+')).Count
        epub = $epubPath
        epubBytes = (Get-Item $epubPath).Length
        epubSha256 = Get-BuildSha256 $epubPath
        excludedChapterProbe = ((($chapterTexts[1] -split "(\r?\n){2,}") | Where-Object { $_ -and $_ -notmatch '^\r?\n+$' } | Select-Object -First 1) -replace '\s+', ' ').Trim().Substring(0, 60)
    }
}

# Shared EPUB packaging for the smoke books: OPF v3 with one XHTML chapter per entry,
# byte-shaped exactly like the packaging New-WholeBookEpub inlined before the casting
# scenarios shared it.
function New-EpubFromChapters {
    param([string]$EpubPath, [string]$Title, [string]$Identifier, [string[]]$ChapterBodies)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $EpubPath) { Remove-Item $EpubPath -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($EpubPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $addEntry = {
            param([string]$Name, [string]$Content)
            $entry = $zip.CreateEntry($Name)
            $writer = New-Object System.IO.StreamWriter($entry.Open(), (New-Object System.Text.UTF8Encoding($false)))
            $writer.Write($Content)
            $writer.Dispose()
        }
        function ConvertTo-Xhtml([string]$ChapterTitle, [string]$Body) {
            $paragraphs = ($Body -split "(\r?\n){2,}") | Where-Object { $_ -and $_ -notmatch '^\r?\n+$' } | ForEach-Object {
                $escaped = [System.Security.SecurityElement]::Escape($_.Trim())
                "<p>$escaped</p>"
            }
            "<?xml version=`"1.0`" encoding=`"utf-8`"?><html xmlns=`"http://www.w3.org/1999/xhtml`"><head><title>$([System.Security.SecurityElement]::Escape($ChapterTitle))</title></head><body><h1>$([System.Security.SecurityElement]::Escape($ChapterTitle))</h1>$([string]::Join("`n", $paragraphs))</body></html>"
        }
        & $addEntry 'mimetype' 'application/epub+zip'
        & $addEntry 'META-INF/container.xml' '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
        $items = ''
        foreach ($index in 1..$ChapterBodies.Count) {
            $items += "<item id=`"itemch{0:d2}xhtml`" href=`"Text/ch{0:d2}.xhtml`" media-type=`"application/xhtml+xml`"/>" -f $index
        }
        $refs = ''
        foreach ($index in 1..$ChapterBodies.Count) { $refs += "<itemref idref=`"itemch{0:d2}xhtml`"/>" -f $index }
        & $addEntry 'OEBPS/content.opf' "<?xml version=`"1.0`" encoding=`"utf-8`"?><package xmlns=`"http://www.idpf.org/2007/opf`" version=`"3.0`" unique-identifier=`"bookid`"><metadata xmlns:dc=`"http://purl.org/dc/elements/1.1/`"><dc:identifier id=`"bookid`">$Identifier</dc:identifier><dc:title>$Title</dc:title><dc:language>en</dc:language></metadata><manifest>$items<item id=`"ncx`" href=`"toc.ncx`" media-type=`"application/x-dtbncx+xml`"/></manifest><spine toc=`"ncx`">$refs</spine></package>"
        foreach ($index in 1..$ChapterBodies.Count) {
            $name = 'OEBPS/Text/ch{0:d2}.xhtml' -f $index
            & $addEntry $name (ConvertTo-Xhtml "Chapter $index" $ChapterBodies[$index - 1])
        }
    } finally {
        $zip.Dispose()
    }
    return $EpubPath
}

function New-CastingAutomaticEpub {
    # Tiny dialogue-heavy book engineered for known adjacency: chapter 1 alternates two named
    # characters through both attribution orders ("X said, "…"" and "…," X said."), so the
    # proximity graph is a dense edge; chapter 2 keeps the pair and adds an unattributed quote
    # and a pure narration sentence, both sandwiched between their attributed lines. No other
    # plausible character entity is name-dropped, so the ranked cast stays completable from
    # the fixture catalog while the real offline BookNLP analysis stays minutes-scale.
    param([string]$BookDir, [string]$LaunchDir)
    New-Item -ItemType Directory -Force -Path $BookDir, $LaunchDir | Out-Null
    $chapter1 = (@(
        'Ella said, "The tide came in early this morning."',
        '"Then we launch before dawn," Marcus said.',
        'Ella said, "The nets are still drying on the pier."',
        '"We will fetch them together," Marcus said.',
        'Ella said, "The wind will rise before noon."',
        '"The forecast always scares the calm water," Marcus said.',
        'Ella said, "Promise me the boat stays close to shore."',
        '"It stays close to shore," Marcus said.'
    ) -join "`n`n")
    $chapter2 = (@(
        'Ella said, "The storm missed the cove entirely."',
        '"The storm missed nothing," Marcus said.',
        '"The gulls are louder than the rain ever was."',
        'Ella laughed and shook the salt from her hair, and the morning felt ordinary again.',
        '"Ordinary is a gift after a storm," Ella said.',
        '"Then let us keep the whole day," Marcus said.'
    ) -join "`n`n")
    $epubPath = Join-Path $LaunchDir 'casting-automatic.epub'
    New-EpubFromChapters -EpubPath $epubPath -Title 'The Harbor Light' `
        -Identifier 'urn:uuid:0c45e1a2-7d30-4f5e-9a6b-c4a7aa021021' -ChapterBodies @($chapter1, $chapter2)
    return [ordered]@{
        source = 'engineered dialogue fixture written by this scenario (no download)'
        title = 'The Harbor Light'
        provenance = 'synthetic two-character dialogue engineered for known adjacency: alternating attributed exchanges, one unattributed quote, one narration sentence between quotes'
        characters = 'Ella, Marcus'
        chapters = 2
        words = ([regex]::Matches(($chapter1 + ' ' + $chapter2), '\S+')).Count
        epub = $epubPath
        epubBytes = (Get-Item $epubPath).Length
        epubSha256 = Get-BuildSha256 $epubPath
    }
}

function Install-FixtureEdgeWorker {
    # Shared by the CastingManual and CastingAutomatic scenarios: the deterministic fixture
    # edge worker is staged OVER the bundle's real worker script because the app hardcodes
    # that path and has no provider override seam. The scenario's catalog is therefore the
    # deterministic fixture, never the live Edge service. Returns the per-spawn control-file
    # path: the app launches the worker with no arguments, so a file read at each one-shot
    # spawn is the minimal deterministic way to flip catalog-ok / catalog-outage mid-session.
    # Test infrastructure only; product code untouched.
    param([string]$AppDir)
    $edgeWorkerDir = Join-Path $AppDir 'workers/edge'
    $fixtureWorkerSource = Join-Path $repo 'tests/fixtures/workers/edge_fixture_worker.py'
    if (-not (Test-Path $fixtureWorkerSource)) { throw "fixture worker missing: $fixtureWorkerSource" }
    Copy-Item $fixtureWorkerSource (Join-Path $edgeWorkerDir 'edge_fixture_worker.py') -Force
    @'
"""Smoke-only dispatcher over the deterministic fixture edge worker.

Staged by the casting smoke scenarios (CastingManual, CastingAutomatic) in place of the
production worker script: the application launches the worker with no arguments, so a mode
control file read at each one-shot spawn is the deterministic catalog-ok / catalog-outage
switch.
"""
import os
import runpy
import sys

_here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _here)
with open(os.path.join(_here, "smoke-mode.txt"), "r", encoding="ascii") as _handle:
    _mode = _handle.read().strip() or "catalog-ok"
print("fixture edge worker dispatcher: mode %s" % _mode, file=sys.stderr, flush=True)
sys.argv = [sys.argv[0], "--mode", _mode]
runpy.run_path(os.path.join(_here, "edge_fixture_worker.py"), run_name="__main__")
'@ | Set-Content -Path (Join-Path $edgeWorkerDir 'worker.py') -Encoding Ascii
    $modeFile = Join-Path $edgeWorkerDir 'smoke-mode.txt'
    Set-Content -Path $modeFile -Value 'catalog-ok' -Encoding Ascii
    return $modeFile
}

function Get-WorkerPythonPids {
    # Live python.exe processes whose command line points into the given application directory.
    param([string]$AppDir)
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    $pids = @()
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'")) {
        if ($process.CommandLine -and $process.CommandLine.ToLowerInvariant().Contains($prefix)) {
            $pids += [int]$process.ProcessId
        }
    }
    return $pids
}

# ---------------- Worker mode: runs ON the isolated desktop, observes and interacts. ----------------

if ($Worker) {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    $job = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($WorkerJson)) | ConvertFrom-Json
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $pidCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$job.ProcessId)
    $deadline = [DateTime]::UtcNow.AddSeconds([int]$job.TimeoutSeconds)
    $steps = New-EvidenceStepList

    function Save-Shot {
        param([System.Windows.Automation.AutomationElement]$Element, [string]$Name)
        $hwnd = [IntPtr]$Element.Current.NativeWindowHandle
        if ($hwnd -eq [IntPtr]::Zero) { return }
        $rect = New-Object StoneTextSmoke.Launcher+RECT
        [void][StoneTextSmoke.Launcher]::GetWindowRect($hwnd, [ref]$rect)
        $width = [Math]::Max(1, $rect.Right - $rect.Left)
        $height = [Math]::Max(1, $rect.Bottom - $rect.Top)
        $bitmap = New-Object System.Drawing.Bitmap($width, $height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $hdc = $graphics.GetHdc()
        [void][StoneTextSmoke.Launcher]::PrintWindow($hwnd, $hdc, [uint32]2)  # PW_RENDERFULLCONTENT
        $graphics.ReleaseHdc($hdc)
        $graphics.Dispose()
        $bitmap.Save((Join-Path $evidenceDir "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
    }

    function Wait-ForWindow {
        param([System.Windows.Automation.Condition]$Condition, [int]$Seconds = 0)
        $waitUntil = if ($Seconds -gt 0) { [DateTime]::UtcNow.AddSeconds($Seconds) } else { $deadline }
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $Condition)
        while ($null -eq $window -and [DateTime]::UtcNow -lt $waitUntil) {
            Start-Sleep -Milliseconds 250
            $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $Condition)
        }
        return $window
    }

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace StoneTextSmoke
{
    public static class DialogNative
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc proc, IntPtr lparam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        // UIA root-children enumeration does not surface the OS file dialog, so discovery
        // goes through Win32: top-level window of the pid, class #32770, title 'Import EPUB'.
        public static IntPtr FileDialogOfPid(uint target)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == "Import EPUB") hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        // MessageBox dialogs share the app title AND class with the main window itself
        // (this app's WPF main window reports class #32770 with no native children), so
        // require the native Button/OK child only a MessageBox owns.
        public static IntPtr MessageBoxOfPid(uint target, string title)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == title && FindWindowExW(h, IntPtr.Zero, "Button", "OK") != IntPtr.Zero) hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);

        // Cross-process child text: GetWindowTextW refuses to send WM_GETTEXT to another
        // process's controls and returns empty, so send it explicitly.
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        public static extern IntPtr SendMessageGetTextW(IntPtr hwnd, uint message, IntPtr wParam, System.Text.StringBuilder lParam);

        private static string ClsOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetClassNameW(h, sb, 256); return sb.ToString(); }
        private static string TtlOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetWindowTextW(h, sb, 256); return sb.ToString(); }

        // Full ground truth: every visible top-level window of the pid with all children
        // (class, caption, WM_GETTEXT text). Used in failure diagnostics so a mismatch between
        // "what the finder matched" and "what is actually on screen" is visible in the report.
        public static string DumpProcessWindows(uint target)
        {
            var report = new System.Collections.Generic.List<string>();
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    report.Add(string.Format("TOP hwnd=0x{0:X} class='{1}' title='{2}'", h.ToInt64(), ClsOf(h), TtlOf(h)));
                    IntPtr prev = IntPtr.Zero;
                    while (true)
                    {
                        IntPtr c = FindWindowExW(h, prev, null, null);
                        if (c == IntPtr.Zero) break;
                        prev = c;
                        int len = (int)SendMessageW(c, 0x000E, IntPtr.Zero, IntPtr.Zero);
                        string t = "";
                        if (len > 0)
                        {
                            var sb = new System.Text.StringBuilder(len + 1);
                            SendMessageGetTextW(c, 0x000D, (IntPtr)(len + 1), sb);
                            t = sb.ToString();
                        }
                        report.Add(string.Format("  CHILD class='{0}' title='{1}' len={2} text='{3}'", ClsOf(c), TtlOf(c), len, t.Length > 120 ? t.Substring(0, 120) : t));
                    }
                }
                return true;
            }, IntPtr.Zero);
            return string.Join("\n", report);
        }
    }
}
'@

    # Audibility proof for the preview scenarios: the peak meter of one process's audio session on
    # the default render device, read through WASAPI. A nonzero session peak is the only honest
    # cross-process "playback started" signal this app exposes; its UI shows no playback state.
    Add-Type -TypeDefinition @'
    using System;
    using System.Runtime.InteropServices;

    namespace StoneTextSmoke
    {
        public static class AudioMeter
        {
            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
            private sealed class MMDeviceEnumeratorCom { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
                [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
                [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
                [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
            }

            [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceCollection
            {
                [PreserveSig] int GetCount(out int count);
                [PreserveSig] int Item(int index, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, int classContext, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
                [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
                [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
                [PreserveSig] int GetState(out int state);
            }

            public static bool HasRenderDevice()
            {
                try
                {
                    var enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorCom();
                    IMMDevice device;
                    if (enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) != 0) return false;
                    return device != null;
                }
                catch (COMException) { return false; }
            }
        }
    }
'@

    # UIA cannot see into this app's native MessageBox subtree (empty Descendants even while
    # the dialog paints); read the Static children through Win32 instead, which cannot lie.
    function Read-MessageBoxText {
        param([IntPtr]$DialogHwnd)
        $lines = @()
        $prev = [IntPtr]::Zero
        while ($true) {
            # [NullString]::Value, not $null: PowerShell marshals $null string P/Invoke args as
            # an EMPTY title filter (matches only empty captions) instead of no filter.
            $staticHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($DialogHwnd, $prev, 'Static', [NullString]::Value)
            if ($staticHwnd -eq [IntPtr]::Zero) { break }
            $prev = $staticHwnd
            # WM_GETTEXTLENGTH (0x000E) then WM_GETTEXT (0x000D): SendMessage crosses into the
            # owner process and its modal loop serves it, unlike GetWindowTextW for children.
            $len = [int][StoneTextSmoke.DialogNative]::SendMessageW($staticHwnd, 0x000E, [IntPtr]::Zero, [IntPtr]::Zero)
            if ($len -gt 0) {
                $sb = New-Object System.Text.StringBuilder ($len + 1)
                [void][StoneTextSmoke.DialogNative]::SendMessageGetTextW($staticHwnd, 0x000D, [IntPtr]($len + 1), $sb)
                $t = $sb.ToString()
                if ($t) { $lines += $t }
            }
        }
        return $lines
    }

    function Invoke-OkButton {
        param([System.Windows.Automation.AutomationElement]$Window)
        $dialogHwnd = [IntPtr]$Window.Current.NativeWindowHandle
        # Retry the caption lookup briefly (the dialog can still be painting its content), then
        # fall back to WM_CLOSE, which dismisses a MessageBox exactly like its OK button.
        $until = [DateTime]::UtcNow.AddSeconds(5)
        while ([DateTime]::UtcNow -lt $until) {
            $buttonHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($dialogHwnd, [IntPtr]::Zero, 'Button', 'OK')
            if ($buttonHwnd -ne [IntPtr]::Zero) {
                # BM_CLICK drives the native dialog without needing window-station input access.
                [void][StoneTextSmoke.DialogNative]::PostMessageW($buttonHwnd, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
                return $true
            }
            Start-Sleep -Milliseconds 250
        }
        [void][StoneTextSmoke.DialogNative]::PostMessageW($dialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        return $true
    }

    # The WPF app owns several top-level windows (a hidden message window plus any dialog).
    # A dialog is the visible window whose descendants contain an OK button. $Seconds bounds
    # the wait; 0 means the scenario-wide deadline.
    function Wait-ForDialog {
        param([System.Windows.Automation.Condition]$Condition, [int]$Seconds = 0)
        $visibleCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::IsOffscreenProperty, $false)
        $waitUntil = if ($Seconds -gt 0) { [DateTime]::UtcNow.AddSeconds($Seconds) } else { $deadline }
        while ([DateTime]::UtcNow -lt $waitUntil) {
            $candidates = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $Condition)
            foreach ($candidate in $candidates) {
                if (-not ($candidate.FindFirst([System.Windows.Automation.TreeScope]::Children, $visibleCondition))) { continue }
                $okCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'OK')
                $ok = $candidate.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $okCondition)
                if ($null -ne $ok) { return $candidate }
            }
            Start-Sleep -Milliseconds 250
        }
        return $null
    }

    function Get-MainWindow {
        $mainNameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'StoneText')
        $mainCondition = New-Object System.Windows.Automation.AndCondition($pidCondition, $mainNameCondition)
        $window = Wait-ForWindow $mainCondition
        if ($null -eq $window) { throw 'Main window did not appear.' }
        return $window
    }

    function Get-AppButton {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$AutomationId)
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)
        $button = $Window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        while ($null -eq $button -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 250
            $Window = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Window.Current.NativeWindowHandle)
            if ($null -ne $Window) { $button = $Window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition) }
        }
        if ($null -eq $button) { throw "button not found: $AutomationId." }
        return $button
    }

    function Invoke-AppButton {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$AutomationId)
        $button = Get-AppButton $Window $AutomationId
        # A real user waits for the button to become clickable (async import finishes, failure
        # settles); poll IsEnabled bounded by the scenario deadline instead of sampling once.
        while (-not $button.Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 250
            $button = Get-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Window.Current.NativeWindowHandle)) $AutomationId
        }
        if (-not $button.Current.IsEnabled) { throw "button '$AutomationId' is disabled." }
        ($button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
        return $button
    }

    # Real user path through the OS picker: invoke Import, then accept the single book file the
    # dialog opens on. Throws if the import itself failed (visible error dialog).
    function Import-EpubThroughPicker {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$FileNameStem)
        Invoke-AppButton $Window 'ImportButton' | Out-Null
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'import-button-invoked' })

        $dialogHwnd = [IntPtr]::Zero
        while ([DateTime]::UtcNow -lt $deadline -and $dialogHwnd -eq [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 250
            $dialogHwnd = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId)
        }
        if ($dialogHwnd -eq [IntPtr]::Zero) { throw 'Open file dialog did not appear.' }
        $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        Save-Shot $dialog 'file-dialog'

        $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $item = $null
        while ([DateTime]::UtcNow -lt $deadline -and -not $item) {
            foreach ($candidate in $dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
                if ($candidate.Current.Name -like "$FileNameStem*") { $item = $candidate; break }
            }
            if (-not $item) { Start-Sleep -Milliseconds 250 }
        }
        if ($null -eq $item) { throw "Book '$FileNameStem' not found in the file dialog." }
        ($item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'book-invoked'; name = $item.Current.Name })

        while ([DateTime]::UtcNow -lt $deadline -and [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -ne [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 250
        }
        if ([StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -ne [IntPtr]::Zero) { throw 'File dialog did not close after accepting the book.' }
        $failureDialog = Wait-ForDialog $pidCondition -Seconds 5
        if ($null -ne $failureDialog) {
            $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
            $lines = @()
            foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
            Save-Shot $failureDialog 'import-failure-dialog'
            throw ('Import failed in the UI: ' + ($lines -join ' | '))
        }
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'file-dialog-accepted' })
    }

    function Read-DialogText {
        param([System.Windows.Automation.AutomationElement]$Dialog, [string]$RequiredMatch)
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $lines = @()
        foreach ($t in $Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
        $joined = $lines -join ' | '
        if ($RequiredMatch -and ($joined -notmatch [System.Text.RegularExpressions.Regex]::Escape($RequiredMatch))) {
            # The candidate element went stale (re-fetched windows can resolve to the main
            # window while the real MessageBox repaints). Scan every window of the process for
            # the required text and read from the window that actually carries it.
            foreach ($candidate in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCondition)) {
                $candidateLines = @()
                foreach ($t in $candidate.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $candidateLines += $t.Current.Name }
                $candidateJoined = $candidateLines -join ' | '
                if ($candidateJoined -match [System.Text.RegularExpressions.Regex]::Escape($RequiredMatch)) {
                    return $candidateLines
                }
            }
        }
        return $lines
    }

    # One analysis attempt per conversion: after the attempt settles (success, failure, or
    # cancellation) the Analyze command stays gated until a fresh import. Bounded poll of the
    # gated (disabled) state so the settle cannot hang the worker.
    function Wait-ButtonDisabled {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$AutomationId, [int]$Seconds = 10)
        $until = [DateTime]::UtcNow.AddSeconds($Seconds)
        $last = $true
        while ([DateTime]::UtcNow -lt $until) {
            try {
                $button = Get-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Window.Current.NativeWindowHandle)) $AutomationId
                $last = $button.Current.IsEnabled
            } catch { $last = $true }
            if (-not $last) { return $true }
            Start-Sleep -Milliseconds 250
        }
        return $false
    }

    function Wait-EdgeCheckboxes {
        param([System.Windows.Automation.AutomationElement]$Window, [int]$Expected)
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
        $boxes = $null
        $lastCount = -1
        while ([DateTime]::UtcNow -lt $deadline) {
            $found = $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition)
            $lastCount = $found.Count
            if ($lastCount -eq $Expected) { $boxes = $found; break }
            Start-Sleep -Milliseconds 250
            $Window = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Window.Current.NativeWindowHandle)
        }
        if ($null -eq $boxes) { throw "Edge rows did not render as $Expected checkboxes (last count $lastCount)." }
        return $boxes
    }

    function Wait-WorkerPythonAlive {
        $prefix = ''
        if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
        while ([DateTime]::UtcNow -lt $deadline) {
            $workers = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
                })
            if ($workers.Count -gt 0) {
                return @($workers | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
            }
            Start-Sleep -Milliseconds 500
        }
        throw 'No worker python process appeared.'
    }

    function Wait-WorkerPythonGone {
        param([int]$Seconds = 60)
        $prefix = ''
        if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
        $waitUntil = [DateTime]::UtcNow.AddSeconds($Seconds)
        while ([DateTime]::UtcNow -lt $waitUntil) {
            $remaining = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
                })
            if ($remaining.Count -eq 0) { return $true }
            Start-Sleep -Milliseconds 500
        }
        return $false
    }

    # Review rows are the ranked Text summaries 'N. Name — M dialogue passages …'; scenarios
    # poll Get-ReviewRowsOnce so the bounded disk sampler can interleave with row reads.
    function Get-ReviewRowsOnce {
        param([System.Windows.Automation.AutomationElement]$Window)
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $names = @()
        foreach ($element in $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
            if ($element.Current.Name -match '^\d+\. .+ dialogue passages?') { $names += $element.Current.Name }
        }
        return ,$names
    }

    # Full user-visible state of every review row: the 'ReviewRow:{CharacterId}' container, its
    # selection checkbox, its name editor value, and the ranked summary parsed into fields so the
    # parent can gate on consumer behavior (rename moved only the name, merge kept the count sum
    # and alias union) instead of raw substrings. Rows are read in document order, which is rank
    # order; every call re-fetches from the window handle because each edit rebuilds all rows.
    function Read-ReviewRowState {
        param([IntPtr]$MainHwnd)
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
        $rows = @()
        $seen = @()
        foreach ($element in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            $rowId = [string]$element.Current.AutomationId
            if ($rowId -notlike 'ReviewRow:*' -or $seen -contains $rowId) { continue }
            $seen += $rowId
            $summary = ''
            foreach ($text in $element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
                if ($text.Current.Name -match '^\d+\. ') { $summary = $text.Current.Name; break }
            }
            $parsed = $null
            if ($summary -match '^(\d+)\. (.+?) — (\d+) dialogue passages?(?: — aliases: (.*))?$') {
                # Statement-valued hashtable members unroll in PS 5.1: a single-element array
                # collapses to its scalar and an empty one becomes $null (serialized as {}),
                # which the parent's alias-union gate then reads as junk. Build the array in a
                # variable first so it survives serialization as a real array.
                $aliasList = @()
                if ($Matches[4]) { $aliasList = @($Matches[4] -split ', ') }
                $parsed = @{
                    rank = [int]$Matches[1]
                    name = $Matches[2]
                    count = [int]$Matches[3]
                    aliases = $aliasList
                }
            }
            $checkbox = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
            $editor = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
            $rows += [ordered]@{
                rowId = $rowId
                characterId = $rowId.Substring('ReviewRow:'.Length)
                summary = $summary
                parsed = $parsed
                selected = ($null -ne $checkbox -and [string]($checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState) -eq 'On')
                proposedName = $(if ($null -ne $editor) { $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } else { '' })
            }
        }
        return ,$rows
    }

    function Get-ReviewRowContainer {
        param([IntPtr]$MainHwnd, [string]$RowId)
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $RowId)
        $container = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $container) { throw "review row not found: $RowId" }
        return $container
    }

    function Set-ReviewRowSelected {
        param([IntPtr]$MainHwnd, [string]$RowId, [bool]$Want)
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
        $checkbox = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        if ($null -eq $checkbox) { throw "selection checkbox not found in $RowId" }
        $toggle = $checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        if (([string]$toggle.Current.ToggleState -eq 'On') -ne $Want) { $toggle.Toggle() }
    }

    # The name editor is driven through the ValuePattern like a real typist's result; the
    # PropertyChanged binding carries the text into the row's ProposedName immediately.
    function Set-ReviewRowProposedName {
        param([IntPtr]$MainHwnd, [string]$RowId, [string]$Value)
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
        $editor = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
        if ($null -eq $editor) { throw "name editor not found in $RowId" }
        ($editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue($Value)
    }

    function Test-EditButtonEnabled {
        param([IntPtr]$MainHwnd, [string]$AutomationId)
        try {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
            $button = Get-AppButton $window $AutomationId
            return [bool]$button.Current.IsEnabled
        } catch { return $false }
    }

    # The edit gates requery through the dispatcher's CommandManager after a selection change;
    # poll briefly so the evidence reads the settled state instead of a pre-requery sample.
    function Wait-EditButtonState {
        param([IntPtr]$MainHwnd, [bool]$RenameWant, [bool]$MergeWant, [int]$Seconds = 5)
        $until = [DateTime]::UtcNow.AddSeconds($Seconds)
        do {
            $renameEnabled = Test-EditButtonEnabled $MainHwnd 'RenameReviewButton'
            $mergeEnabled = Test-EditButtonEnabled $MainHwnd 'MergeReviewButton'
            if ($renameEnabled -eq $RenameWant -and $mergeEnabled -eq $MergeWant) { break }
            Start-Sleep -Milliseconds 250
        } while ([DateTime]::UtcNow -lt $until)
        return @{ renameEnabled = $renameEnabled; mergeEnabled = $mergeEnabled }
    }

    # Bounded poll until the re-read rows satisfy the predicate; every edit rebuilds the rows,
    # so the predicate always reads a fresh snapshot instead of stale element references.
    function Wait-ReviewRows {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        while ([DateTime]::UtcNow -lt $deadline) {
            $rows = Read-ReviewRowState $MainHwnd
            if (& $Predicate $rows) { return ,$rows }
            Start-Sleep -Milliseconds 250
        }
        throw 'Review rows never reached the expected post-edit state.'
    }

    # Casting-phase UIA helpers, shared verbatim by the CastingManual and CastingAutomatic
    # driver cases (hoisted out of the CastingManual case, bodies byte-identical). The
    # EdgePreview case defines its own same-name Wait-CastingRows / Find-ElementById /
    # Invoke-ButtonById locals at case runtime, which intentionally shadow these for that
    # scenario only.
                # Casting-phase lookups use one client-side filtered walk per lookup: fast, and
                # only elements genuinely reachable in the live tree.
                function Find-ElementById {
                    param([IntPtr]$MainHwnd, [string]$Id)
                    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                    if ($null -eq $live) { return $null }
                    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        if ([string]$element.Current.AutomationId -eq $Id) { return $element }
                    }
                    return $null
                }

                function Wait-ElementById {
                    param([IntPtr]$MainHwnd, [string]$Id, [int]$Seconds = 30)
                    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
                    while ([DateTime]::UtcNow -lt $until) {
                        $element = Find-ElementById $MainHwnd $Id
                        if ($null -ne $element) { return $element }
                        Start-Sleep -Milliseconds 300
                    }
                    throw "element not reachable through the UIA tree: $Id"
                }

                function Invoke-ButtonById {
                    param([IntPtr]$MainHwnd, [string]$Id)
                    $button = Wait-ElementById $MainHwnd $Id
                    if (-not $button.Current.IsEnabled) { throw "button is disabled: $Id" }
                    ($button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                }

                # Any app MessageBox during casting is an unexpected failure (the mid-session
                # outage surfaces as the stale notice, never a dialog): fail with its real text.
                function Read-AppDialogLines {
                    $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
                    if ($dialogHwnd -eq [IntPtr]::Zero) { return $null }
                    return (Read-MessageBoxText $dialogHwnd)
                }

                function Get-CastingRowIds {
                    param([IntPtr]$MainHwnd)
                    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                    $ids = @()
                    if ($null -eq $live) { return ,$ids }
                    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        $id = [string]$element.Current.AutomationId
                        if ($id -like 'CastingRow:*') { $ids += $id.Substring('CastingRow:'.Length) }
                    }
                    return ,$ids
                }

                # Settles when the row set is stable across two reads and satisfies the
                # membership predicate; every call re-walks because filter toggles rebuild rows.
                function Wait-CastingRows {
                    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
                    $previous = ''
                    while ([DateTime]::UtcNow -lt $deadline) {
                        $ids = Get-CastingRowIds $MainHwnd
                        $joined = ($ids | Sort-Object) -join '|'
                        if ($joined -ne '' -and $joined -eq $previous -and (& $Predicate $ids)) { return ,$ids }
                        $previous = $joined
                        $failureLines = Read-AppDialogLines
                        if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
                        Start-Sleep -Milliseconds 400
                    }
                    throw 'casting rows never settled into the expected state.'
                }

                function Get-RoleRowIds {
                    param([IntPtr]$MainHwnd)
                    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                    $ids = @()
                    if ($null -eq $live) { return ,$ids }
                    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        $id = [string]$element.Current.AutomationId
                        if ($id -like 'CastingRoleRow:*') { $ids += $id }
                    }
                    return ,$ids
                }

                function Get-RoleRowState {
                    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
                    $row = Find-ElementById $MainHwnd $RoleAutoId
                    if ($null -eq $row) { return $null }
                    $assignCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleAssignment')
                    $assign = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $assignCondition)
                    $problemCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProblem')
                    $problem = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $problemCondition)
                    $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
                    $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
                    $preference = ''
                    if ($null -ne $combo) {
                        try {
                            $selection = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                            if ($selection.Count -ge 1) { $preference = [string]$selection[0].Current.Name }
                        } catch { $preference = '' }
                    }
                    return [ordered]@{
                        assignment = $(if ($null -ne $assign) { [string]$assign.Current.Name } else { '' })
                        problem = $(if ($null -ne $problem) { [string]$problem.Current.Name } else { '' })
                        preference = $preference
                    }
                }

                function Wait-RoleAssignment {
                    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Expected)
                    $until = [DateTime]::UtcNow.AddSeconds(15)
                    $last = ''
                    while ([DateTime]::UtcNow -lt $until) {
                        $state = Get-RoleRowState $MainHwnd $RoleAutoId
                        $last = [string]$state.assignment
                        if ($last -eq $Expected) { return $last }
                        Start-Sleep -Milliseconds 300
                    }
                    throw "role '$RoleAutoId' assignment never became '$Expected' (last: '$last')."
                }

                # Role rows are containers of a single-select ListBox with no checkbox: climb
                # from the labeled row to the first ancestor carrying SelectionItemPattern.
                function Select-RoleRow {
                    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
                    $row = Wait-ElementById $MainHwnd $RoleAutoId
                    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
                    $node = $row
                    for ($depth = 0; $depth -lt 10 -and $null -ne $node; $depth++) {
                        try {
                            ($node.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
                            return
                        } catch {
                            $node = $walker.GetParent($node)
                        }
                    }
                    throw "no selectable container found for role row $RoleAutoId"
                }

                function Wait-PickerTitle {
                    param([IntPtr]$MainHwnd, [string]$RoleDisplayName)
                    if (-not $RoleDisplayName) { throw 'picker title wait needs a nonempty role display name.' }
                    $until = [DateTime]::UtcNow.AddSeconds(10)
                    while ([DateTime]::UtcNow -lt $until) {
                        $title = Find-ElementById $MainHwnd 'CastingPickerTitle'
                        if ($null -ne $title -and ([string]$title.Current.Name).Contains($RoleDisplayName)) {
                            return [string]$title.Current.Name
                        }
                        Start-Sleep -Milliseconds 300
                    }
                    throw "picker title never named the role '$RoleDisplayName'."
                }

                function Get-CastingRowState {
                    param([IntPtr]$MainHwnd, [string]$VoiceId)
                    $row = Find-ElementById $MainHwnd "CastingRow:$VoiceId"
                    if ($null -eq $row) { return $null }
                    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
                    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
                    return [ordered]@{
                        present = $true
                        rowName = [string]$row.Current.Name
                        checkboxPresent = ($null -ne $checkbox)
                        checkboxEnabled = ($null -ne $checkbox -and $checkbox.Current.IsEnabled)
                        checked = ($null -ne $checkbox -and [string]($checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState) -eq 'On')
                    }
                }

                function Invoke-CastingRowSelect {
                    param([IntPtr]$MainHwnd, [string]$VoiceId)
                    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
                    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
                    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
                    if ($null -eq $checkbox) { throw "select control not found in casting row $VoiceId" }
                    if (-not $checkbox.Current.IsEnabled) { throw "select control is disabled for casting row $VoiceId" }
                    ($checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)).Toggle()
                }

                # The reserved-voice refusal has two surfaces: the disabled select control, and
                # the view model's restore when a container-level selection still slips
                # through. Both attempts and the post-state are recorded.
                function Attempt-SelectReservedRow {
                    param([IntPtr]$MainHwnd, [string]$VoiceId)
                    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
                    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
                    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
                    $result = [ordered]@{
                        voiceId = $VoiceId
                        checkboxPresent = ($null -ne $checkbox)
                        checkboxDisabled = ($null -ne $checkbox -and -not $checkbox.Current.IsEnabled)
                        toggleThrew = $false
                        toggleError = ''
                        containerSelectAttempted = $false
                    }
                    if ($null -eq $checkbox) { return $result }
                    try {
                        ($checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)).Toggle()
                        Start-Sleep -Milliseconds 400
                    } catch {
                        $result.toggleThrew = $true
                        $result.toggleError = $_.Exception.GetType().Name + ': ' + [string]$_.Exception.Message
                    }
                    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
                    $node = $walker.GetParent($row)
                    for ($depth = 0; $depth -lt 10 -and $null -ne $node; $depth++) {
                        try {
                            ($node.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
                            $result.containerSelectAttempted = $true
                            break
                        } catch {
                            $node = $walker.GetParent($node)
                        }
                    }
                    Start-Sleep -Milliseconds 600
                    return $result
                }

                function Set-FilterToggle {
                    param([IntPtr]$MainHwnd, [string]$AutomationId, [bool]$Want)
                    $checkbox = Wait-ElementById $MainHwnd $AutomationId
                    $toggle = $checkbox.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                    if (([string]$toggle.Current.ToggleState -eq 'On') -ne $Want) {
                        $toggle.Toggle()
                        Start-Sleep -Milliseconds 400
                    }
                }

                function Read-ReadinessText {
                    param([IntPtr]$MainHwnd)
                    $element = Find-ElementById $MainHwnd 'CastingReadiness'
                    if ($null -eq $element) { return '' }
                    return [string]$element.Current.Name
                }

                function Read-StaleNotice {
                    param([IntPtr]$MainHwnd)
                    $element = Find-ElementById $MainHwnd 'CastingStaleNotice'
                    if ($null -eq $element) { return '' }
                    return [string]$element.Current.Name
                }

                function Wait-ReadinessText {
                    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
                    while ([DateTime]::UtcNow -lt $deadline) {
                        $text = Read-ReadinessText $MainHwnd
                        if (& $Predicate $text) { return $text }
                        $failureLines = Read-AppDialogLines
                        if ($null -ne $failureLines) { throw ('unexpected failure dialog while waiting on readiness: ' + ($failureLines -join ' | ')) }
                        Start-Sleep -Milliseconds 400
                    }
                    throw "readiness never reached the expected state (last: '$(Read-ReadinessText $MainHwnd)')."
                }

                # The character's preference editor: expand the row's combo, pick by name,
                # collapse. The popup realizes its items only while expanded.
                function Set-RolePreference {
                    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Choice)
                    $row = Wait-ElementById $MainHwnd $RoleAutoId
                    $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
                    $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
                    if ($null -eq $combo) { throw "preference combo not found in $RoleAutoId" }
                    $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                    $expand.Expand()
                    Start-Sleep -Milliseconds 400
                    try {
                        $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
                            [System.Windows.Automation.AutomationElement]::NameProperty, $Choice)
                        $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
                        if ($null -eq $item) { throw "preference choice '$Choice' not offered in $RoleAutoId" }
                        ($item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
                    } finally {
                        Start-Sleep -Milliseconds 300
                        try { $expand.Collapse() } catch { }
                    }
                }

                # The control file the staged dispatcher reads per one-shot worker spawn: the
                # outage path flips it mid-session, product code untouched.
                function Set-FixtureMode {
                    param([string]$Mode, [string]$StepName)
                    Set-Content -Path $job.WorkerModeFile -Value $Mode -Encoding Ascii
                    Add-EvidenceStep -Steps $steps -Step (@{ step = $StepName; mode = $Mode })
                }


    try {
        switch ($job.Scenario) {
            { $_ -in 'ConfigFailure', 'SecondCopy' } {
                $window = Wait-ForDialog $pidCondition
                if ($null -eq $window) { throw 'No error dialog appeared.' }
                $text = $window.Current.Name
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'error-window-text'; text = $text })
                $tag = if ($job.Scenario -eq 'ConfigFailure') { 'config-failure-dialog' } else { 'second-copy-refusal' }
                Save-Shot $window $tag
                Invoke-OkButton $window
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'ok-clicked' })
            }
            'ImportInteraction' {
                $mainNameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'StoneText')
                $mainCondition = New-Object System.Windows.Automation.AndCondition($pidCondition, $mainNameCondition)
                $window = Wait-ForWindow $mainCondition
                if ($null -eq $window) { throw 'Main window did not appear.' }
                Save-Shot $window 'main-window-empty'

                # Real user path: click Import EPUB…, then double-click the fixture in the
                # OS file picker. UIA root-children cannot see the picker (an owned window);
                # discovery goes through Win32 and interaction through its own UIA provider.
                $buttonCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
                $button = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
                if ($null -eq $button) { throw 'Import button not found.' }
                ($button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'import-button-invoked' })

                $dialogHwnd = [IntPtr]::Zero
                while ([DateTime]::UtcNow -lt $deadline -and $dialogHwnd -eq [IntPtr]::Zero) {
                    Start-Sleep -Milliseconds 250
                    $dialogHwnd = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId)
                }
                if ($dialogHwnd -eq [IntPtr]::Zero) { throw 'Open file dialog did not appear.' }
                $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
                Save-Shot $dialog 'file-dialog'

                # Double-click the fixture in the shell view: the provider-side invoke is the
                # dialog's own accept path; native message synthesis does not reach it.
                $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
                $item = $null
                while ([DateTime]::UtcNow -lt $deadline -and -not $item) {
                    foreach ($candidate in $dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
                        $name = $candidate.Current.Name
                        if ($name -eq 'fixture' -or $name -eq 'fixture.epub') { $item = $candidate; break }
                    }
                    if (-not $item) { Start-Sleep -Milliseconds 250 }
                }
                if ($null -eq $item) { throw 'Fixture item not found in the file dialog.' }
                ($item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'fixture-invoked'; name = $item.Current.Name })

                # The dialog must close. If a visible error MessageBox appears instead, the
                # import failed: surface its text.
                while ([DateTime]::UtcNow -lt $deadline -and [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -ne [IntPtr]::Zero) {
                    Start-Sleep -Milliseconds 250
                }
                if ([StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -ne [IntPtr]::Zero) { throw 'File dialog did not close after accepting the fixture.' }
                $failureDialog = Wait-ForDialog $pidCondition -Seconds 5
                if ($null -ne $failureDialog) {
                    $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
                    $lines = @()
                    foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
                    Save-Shot $failureDialog 'import-failure-dialog'
                    throw ('Import failed in the UI: ' + ($lines -join ' | '))
                }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'file-dialog-accepted' })

                # A 12-chapter fixture renders exactly 10 edge rows. Poll through the saved
                # window handle: a root-children re-scan is unreliable after the owned dialog
                # episode, while handle-based element access reads the live subtree.
                $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
                $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
                $boxes = $null
                $lastCount = -1
                while ([DateTime]::UtcNow -lt $deadline) {
                    $window = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
                    if ($null -ne $window) {
                        $found = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition)
                        $lastCount = $found.Count
                        if ($lastCount -eq 10) { $boxes = $found; break }
                    }
                    Start-Sleep -Milliseconds 250
                }
                if ($null -eq $boxes) {
                    $types = @{}
                    $everything = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
                    foreach ($element in $everything) {
                        $t = [string]$element.Current.ControlType.ProgrammaticName
                        if (-not $types.ContainsKey($t)) { $types[$t] = 0 }
                        $types[$t] = $types[$t] + 1
                    }
                    Save-Shot $window 'edge-rows-failure'
                    $summary = ($types.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ' '
                    throw "Edge rows did not render as 10 checkboxes (last count $lastCount). Controls: $summary"
                }
                $names = @()
                foreach ($box in $boxes) { $names += $box.Current.Name }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edge-rows'; count = $boxes.Count; names = $names })
                Save-Shot $window 'edge-rows'

                # Every row starts included; the toggles switch exactly the requested rows off.
                foreach ($box in $boxes) {
                    $state = [string]($box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)
                    if ($state -ne 'On') { throw "Edge row '$($box.Current.Name)' did not start included (state: $state)." }
                }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edge-rows-initially-included' })

                foreach ($index in @($job.ToggleRows)) {
                    $toggle = $boxes[$index].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                    $toggle.Toggle()
                    Start-Sleep -Milliseconds 200
                }

                $expectedOff = @{}
                foreach ($index in @($job.ToggleRows)) { $expectedOff[[int]$index] = $true }
                for ($attempt = 0; $attempt -lt 5; $attempt++) {
                    $mismatches = @()
                    for ($index = 0; $index -lt $boxes.Count; $index++) {
                        $state = [string]($boxes[$index].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)
                        $want = if ($expectedOff.ContainsKey($index)) { 'Off' } else { 'On' }
                        if ($state -ne $want) { $mismatches += "row $index ('$($boxes[$index].Current.Name)') is $state, expected $want" }
                    }
                    if ($mismatches.Count -eq 0) { break }
                    Start-Sleep -Milliseconds 300
                }
                if ($mismatches.Count -gt 0) { throw ("Checkbox states wrong after toggling: " + ($mismatches -join '; ')) }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'toggle-states-verified'; toggledOff = @($job.ToggleRows) })
                Save-Shot $window 'edge-rows-toggled'

                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
            }
            'BookAnalysis' {
                $window = Get-MainWindow
                Save-Shot $window 'analysis-main-window-empty'
                Import-EpubThroughPicker $window $job.BookStem

                $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
                $boxes = Wait-EdgeCheckboxes ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) ([int]$job.ExpectedRows)
                $names = @()
                foreach ($box in $boxes) { $names += $box.Current.Name }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edge-rows'; count = $boxes.Count; names = $names })

                foreach ($index in @($job.ToggleRows)) {
                    $toggle = $boxes[$index].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                    $toggle.Toggle()
                    Start-Sleep -Milliseconds 200
                }
                $expectedOff = @{}
                foreach ($index in @($job.ToggleRows)) { $expectedOff[[int]$index] = $true }
                $mismatches = @()
                for ($attempt = 0; $attempt -lt 5; $attempt++) {
                    $mismatches = @()
                    for ($index = 0; $index -lt $boxes.Count; $index++) {
                        $state = [string]($boxes[$index].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)
                        $want = if ($expectedOff.ContainsKey($index)) { 'Off' } else { 'On' }
                        if ($state -ne $want) { $mismatches += "row $index is $state, expected $want" }
                    }
                    if ($mismatches.Count -eq 0) { break }
                    Start-Sleep -Milliseconds 300
                }
                if ($mismatches.Count -gt 0) { throw ('excluded chapter toggles wrong: ' + ($mismatches -join '; ')) }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'chapters-excluded'; toggledOff = @($job.ToggleRows) })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'analysis-edge-rows'

                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })

                $workers = Wait-WorkerPythonAlive
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

                # Actual peak analysis work disk, sampled while the model runs: the peak of the
                # conversion's work tree over the whole run, not the final size mislabeled.
                # Bounded sampler: one recursive file-size walk every 5 seconds.
                function Measure-WorkDiskBytes {
                    param([string]$Root)
                    $total = 0
                    foreach ($file in @(Get-ChildItem $Root -Recurse -File -ErrorAction SilentlyContinue)) { $total += $file.Length }
                    return $total
                }
                $diskRoot = Join-Path $job.DataRoot 'work'
                $peakDiskBytes = [int64]0
                $endDiskBytes = [int64]0
                $diskSamples = 0
                $rows = $null
                $previousRows = ''
                while ([DateTime]::UtcNow -lt $deadline) {
                    $current = Measure-WorkDiskBytes -Root $diskRoot
                    if ($current -gt $peakDiskBytes) { $peakDiskBytes = $current }
                    $endDiskBytes = $current
                    $diskSamples++
                    $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
                    if ($null -ne $liveWindow) {
                        $names = Get-ReviewRowsOnce $liveWindow
                        $joined = $names -join "`n"
                        if ($names.Count -ge 1 -and $joined -eq $previousRows) { $rows = $names; break }
                        $previousRows = $joined
                    }
                    Start-Sleep -Seconds 5
                }
                if ($null -eq $rows) { throw 'Review rows never stabilized.' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'work-disk'; peakBytes = $peakDiskBytes; endBytes = $endDiskBytes; samples = $diskSamples })
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; rows = $rows })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'review-rows'

                # The review UI must show up to three source-span dialogue samples per row and
                # state the best-effort attribution limitation next to the review.
                $sampleCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewSample')
                $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
                $sampleTexts = @()
                foreach ($element in $liveWindow.FindAll([System.Windows.Automation.TreeScope]::Descendants, $sampleCondition)) {
                    $sampleTexts += $element.Current.Name
                }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-samples'; count = $sampleTexts.Count; samples = @($sampleTexts | Select-Object -First 12) })
                $limitationCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AttributionLimitation')
                $limitation = $liveWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $limitationCondition)
                $limitationText = if ($null -ne $limitation) { $limitation.Current.Name } else { '' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'attribution-limitation'; present = ($limitationText.Length -gt 0); text = $limitationText })

                # The client contract is worker-exit-before-review: prove it live. The worker
                # process must be gone at the moment the review is on screen.
                $workerGone = Wait-WorkerPythonGone 90
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-review'; workerGone = $workerGone })

                # One analysis attempt per conversion: after the completed run the Analyze
                # command stays gated until a fresh import; the review rows above remain the
                # valid result. No repeat click can start a second worker on this conversion.
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-gated-after-success'; gated = (Wait-ButtonDisabled ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton') })

                # --- Review edits through the real WPF controls: rename one row, then merge two. ---
                # Deterministic targets: rename the top-ranked row, then merge the two top-ranked
                # rows of the rebuilt list (rank order is deterministic for identical inputs).
                $before = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -ge 2 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-before'; rows = $before })
                $gates = Wait-EditButtonState $mainHwnd $false $false
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edit-gates-no-selection'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })

                $renameTarget = $before[0]
                $newName = 'Renamed By Smoke'
                Set-ReviewRowSelected $mainHwnd $renameTarget.rowId $true
                $gates = Wait-EditButtonState $mainHwnd $true $false
                $oneSelected = Read-ReviewRowState $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edit-gates-one-selected'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled; selectedIds = @($oneSelected | Where-Object { $_.selected } | ForEach-Object { $_.characterId }) })

                Set-ReviewRowProposedName $mainHwnd $renameTarget.rowId $newName
                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'RenameReviewButton'
                $afterRename = Wait-ReviewRows $mainHwnd { param($rows) @($rows | Where-Object { $_.rowId -eq $renameTarget.rowId -and $_.parsed -and $_.parsed.name -eq $newName }).Count -eq 1 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-after-rename'; renamedId = $renameTarget.characterId; newName = $newName; rows = $afterRename })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'review-after-rename'

                $beforeMerge = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -ge 2 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-before-merge'; rows = $beforeMerge })
                $mergeRowIds = @($beforeMerge[0].rowId, $beforeMerge[1].rowId)
                Set-ReviewRowSelected $mainHwnd $mergeRowIds[0] $true
                Set-ReviewRowSelected $mainHwnd $mergeRowIds[1] $true
                $gates = Wait-EditButtonState $mainHwnd $false $true
                $twoSelected = Read-ReviewRowState $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edit-gates-two-selected'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled; selectedIds = @($twoSelected | Where-Object { $_.selected } | ForEach-Object { $_.characterId }) })

                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
                $afterMerge = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -eq ($beforeMerge.Count - 1) }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-after-merge'; mergedIds = @($beforeMerge[0].characterId, $beforeMerge[1].characterId); rows = $afterMerge })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'review-after-merge'
                $gates = Wait-EditButtonState $mainHwnd $false $false
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'edit-gates-after-merge'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })

                # Review edits must never re-run the NLP worker: it exited before the review
                # appeared, and it must still be gone after rename and merge touched the rows.
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'no-rerun-after-edits'; workerGone = (Wait-WorkerPythonGone 15) })

                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
            }
            'AnalysisAssets' {
                $window = Get-MainWindow
                Import-EpubThroughPicker $window 'fixture'
                Invoke-AppButton $window 'AnalyzeButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })

                # Both variants now fail at the application's pre-spawn asset validation: missing
                # assets by the structural check, corrupt content by the manifest pin hash at the
                # exact production path. Both fail in seconds; no model loads.
                $requiredText = if ($job.AssetsMode -eq 'missing') { 'Missing worker bundle assets' } else { 'failed verification' }
                # Find, read, and dismiss in one fast pass: the dialog is the expected proof
                # artifact and must not sit around unread.
                $lines = @()
                $dialogHwnd = [IntPtr]::Zero
                $textUntil = [DateTime]::UtcNow.AddSeconds(240)
                while ([DateTime]::UtcNow -lt $textUntil) {
                    $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
                    if ($dialogHwnd -ne [IntPtr]::Zero) {
                        $lines = Read-MessageBoxText $dialogHwnd
                        if (($lines -join ' | ') -match [System.Text.RegularExpressions.Regex]::Escape($requiredText)) { break }
                        if (-not [StoneTextSmoke.DialogNative]::IsWindow($dialogHwnd)) { $dialogHwnd = [IntPtr]::Zero }
                    }
                    Start-Sleep -Milliseconds 250
                }
                if ($dialogHwnd -eq [IntPtr]::Zero -or ($lines -join ' | ') -notmatch [System.Text.RegularExpressions.Regex]::Escape($requiredText)) {
                    throw ("failure dialog not satisfied '$requiredText'; found='({0})' lastHwnd=0x{1:X} isWindow={2} pidWindows:`n{3}" -f
                        (($lines -join ' | ').Substring(0, [Math]::Min(200, ($lines -join ' | ').Length))),
                        $dialogHwnd.ToInt64(),
                        ([StoneTextSmoke.DialogNative]::IsWindow($dialogHwnd)),
                        [StoneTextSmoke.DialogNative]::DumpProcessWindows([uint32]$job.ProcessId))
                }
                $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
                Save-Shot $dialog "$($job.EvidenceTag)-dialog"
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'failure-dialog'; text = ($lines -join ' | ') })
                Invoke-OkButton $dialog
                # Confirmed dismissal: while the modal lives, the app's UI thread is inside it
                # and any post-failure state read sees the pre-settle world.
                $goneUntil = [DateTime]::UtcNow.AddSeconds(10)
                while ([DateTime]::UtcNow -lt $goneUntil -and [StoneTextSmoke.DialogNative]::IsWindow($dialogHwnd)) {
                    Invoke-OkButton $dialog
                    Start-Sleep -Milliseconds 250
                }
                if ([StoneTextSmoke.DialogNative]::IsWindow($dialogHwnd)) { throw ('Dialog did not dismiss after OK; pidWindows:`n' + [StoneTextSmoke.DialogNative]::DumpProcessWindows([uint32]$job.ProcessId)) }

                # The failed attempt consumed this conversion's one analysis: the Analyze
                # command stays gated until a fresh import, exactly like success and
                # cancellation (no partial state, and no second attempt on a spent conversion).
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-gated-after-failure'; gated = (Wait-ButtonDisabled $window 'AnalyzeButton') })
                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
            }
            'AnalysisInterrupt' {
                $window = Get-MainWindow
                Import-EpubThroughPicker $window 'fixture'
                Invoke-AppButton $window 'AnalyzeButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })

                $workers = Wait-WorkerPythonAlive
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

                switch ($job.Phase) {
                    'cancel' {
                        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$window.Current.NativeWindowHandle)) 'CancelAnalysisButton'
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'cancel-clicked' })
                        $lines = @()
                        $cancelHwnd = [IntPtr]::Zero
                        $textUntil = [DateTime]::UtcNow.AddSeconds(240)
                        while ([DateTime]::UtcNow -lt $textUntil) {
                            $cancelHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
                            if ($cancelHwnd -ne [IntPtr]::Zero) {
                                $lines = Read-MessageBoxText $cancelHwnd
                                if ((($lines -join ' ') -match 'cancel') -or (($lines -join ' ') -match 'terminated')) { break }
                            }
                            Start-Sleep -Milliseconds 250
                        }
                        if ($cancelHwnd -eq [IntPtr]::Zero) { throw 'No cancellation dialog appeared.' }
                        $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($cancelHwnd)
                        Save-Shot $dialog 'cancel-dialog'
                        if ((($lines -join ' ') -notmatch 'cancel') -and (($lines -join ' ') -notmatch 'terminated')) {
                            throw ('cancellation dialog text unexpected: ' + ($lines -join ' | '))
                        }
                        Invoke-OkButton $dialog
                        $goneUntil = [DateTime]::UtcNow.AddSeconds(10)
                        while ([DateTime]::UtcNow -lt $goneUntil -and [StoneTextSmoke.DialogNative]::IsWindow($cancelHwnd)) {
                            Invoke-OkButton $dialog
                            Start-Sleep -Milliseconds 250
                        }
                        if ([StoneTextSmoke.DialogNative]::IsWindow($cancelHwnd)) { throw 'Cancel dialog did not dismiss.' }
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'cancel-dialog'; text = ($lines -join ' | ') })

                        # No review rows may exist, and the spent conversion keeps Analyze
                        # gated until a fresh import (the cancelled attempt was the one attempt).
                        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
                        $rowCount = 0
                        $live = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$window.Current.NativeWindowHandle)
                        if ($null -ne $live) {
                            foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
                                if ($element.Current.Name -match '^\d+\. .+ dialogue passages?') { $rowCount++ }
                            }
                        }
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'settled'; reviewRowCount = $rowCount; analyzeGated = (Wait-ButtonDisabled $live 'AnalyzeButton') })
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-gone'; workerGone = (Wait-WorkerPythonGone 90) })
                        ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
                    }
                    'shutdown' {
                        # Closing during analysis: the app must drain the analysis gracefully and
                        # exit on its own; the parent verifies exit, no orphan, no committed result.
                        ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'close-requested-during-analysis' })
                    }
                    'kill' {
                        # Parent kills the app process hard; kill-on-close job must reap the worker.
                        Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-observed-awaiting-kill' })
                    }
                }
            }
            'EdgePreview' {
                # Opt-in live-service scenario: real catalog fetch, real MP3 previews of the
                # fixed preview sentence, real synthesis cancellation, the close-before-delete
                # file release, PCM WAV playback through the production MediaPlayer class, and
                # the committed 24 kHz/96 kbps mono MP3 probed by frame-walk arithmetic.
                Add-Type -AssemblyName WindowsBase
                Add-Type -AssemblyName PresentationCore

                function Get-PreviewFileNames {
                    param([string]$Directory)
                    if (-not (Test-Path $Directory)) { return @() }
                    return @(Get-ChildItem $Directory -File -ErrorAction SilentlyContinue | ForEach-Object Name)
                }

                function Read-PreviewFailureDialog {
                    $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
                    if ($dialogHwnd -eq [IntPtr]::Zero) { return $null }
                    return (Read-MessageBoxText $dialogHwnd)
                }

                # Casting rows carry the normalized catalog; the count must settle across two
                # consecutive reads, and a visible failure dialog (first-fetch outage) fails with
                # its real text instead of a timeout.
                function Wait-CastingRows {
                    param([IntPtr]$MainHwnd)
                    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                    $lastCount = -1
                    while ([DateTime]::UtcNow -lt $deadline) {
                        $voiceIds = @()
                        foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                            $id = [string]$element.Current.AutomationId
                            if ($id -like 'CastingRow:*') { $voiceIds += $id.Substring('CastingRow:'.Length) }
                        }
                        if ($voiceIds.Count -gt 0 -and $voiceIds.Count -eq $lastCount) { return ,$voiceIds }
                        $lastCount = $voiceIds.Count
                        $failureLines = Read-PreviewFailureDialog
                        if ($null -ne $failureLines) { throw ('catalog refresh failure dialog: ' + ($failureLines -join ' | ')) }
                        Start-Sleep -Milliseconds 400
                        $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                        if ($null -eq $live) { throw 'Main window closed while waiting for casting rows.' }
                    }
                    throw 'Casting rows never appeared after the catalog refresh.'
                }

                # Casting-phase lookups use one client-side filtered walk per lookup: it is fast
                # (tens of ms) and only ever returns elements that are genuinely reachable.
                function Find-ElementById {
                    param([IntPtr]$MainHwnd, [string]$Id)
                    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                    if ($null -eq $live) { return $null }
                    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        if ([string]$element.Current.AutomationId -eq $Id) { return $element }
                    }
                    return $null
                }

                function Invoke-ButtonById {
                    param([IntPtr]$MainHwnd, [string]$Id)
                    $button = $null
                    $findUntil = [DateTime]::UtcNow.AddSeconds(60)
                    while ($null -eq $button -and [DateTime]::UtcNow -lt $findUntil) {
                        $button = Find-ElementById $MainHwnd $Id
                        if ($null -eq $button) { Start-Sleep -Milliseconds 500 }
                    }
                    if ($null -eq $button) { throw "button not reachable through the UIA tree: $Id" }
                    if (-not $button.Current.IsEnabled) { throw "button is disabled: $Id" }
                    ($button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                    return $button
                }

                function Find-CastingRow {
                    param([IntPtr]$MainHwnd, [string]$VoiceId)
                    return Find-ElementById $MainHwnd "CastingRow:$VoiceId"
                }

                function Invoke-CastingRowPlay {
                    param([IntPtr]$MainHwnd, [string]$VoiceId)
                    $row = Find-CastingRow $MainHwnd $VoiceId
                    if ($null -eq $row) { throw "casting row not found: $VoiceId" }
                    $playCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowPlay')
                    $play = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $playCondition)
                    if ($null -eq $play) { throw "play button not found in casting row $VoiceId" }
                    if (-not $play.Current.IsEnabled) { throw "play button disabled for casting row $VoiceId" }
                    ($play.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                }

                function Wait-ProcessIdsGone {
                    param([int[]]$Ids, [int]$Seconds = 60)
                    $waitUntil = [DateTime]::UtcNow.AddSeconds($Seconds)
                    while ([DateTime]::UtcNow -lt $waitUntil) {
                        $alive = @($Ids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                        if ($alive.Count -eq 0) { return $true }
                        Start-Sleep -Milliseconds 250
                    }
                    return $false
                }

                # Edge workers only: a BookNLP analysis worker (started by a stray Analyze
                # activation) also runs python.exe under the app directory, so the preview
                # phases match on the worker script path, never on the app directory alone.
                function Get-EdgeWorkerProcesses {
                    return @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                            $_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains('workers\edge\worker.py')
                        })
                }

                # The one-shot preview worker lives only a few seconds, so the sighting poll uses
                # Get-Process (millisecond snapshots); a WMI Win32_Process query is seconds late on
                # its first call and can miss the whole lifetime. Sampling starts immediately after
                # the click, so the replacement click lands while the worker is still mid-flight.
                function Wait-EdgeWorkerAlive {
                    param([string]$AppDir, [int]$Seconds = 30)
                    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
                    while ([DateTime]::UtcNow -lt $until) {
                        $workers = @(Get-Process python -ErrorAction SilentlyContinue | Where-Object {
                                $_.Path -and $_.Path -like "$AppDir*"
                            })
                        if ($workers.Count -gt 0) {
                            return @($workers | ForEach-Object { "{0}: {1}" -f $_.Id, $_.Path })
                        }
                        # A failed spawn surfaces as the app's preview-failure dialog; waiting on
                        # past it would burn the whole phase deadline, so fail with its real text.
                        $failureLines = Read-PreviewFailureDialog
                        if ($null -ne $failureLines) { throw ('preview failure dialog before any worker appeared: ' + ($failureLines -join ' | ')) }
                        Start-Sleep -Milliseconds 100
                    }
                    throw 'No edge worker python process appeared.'
                }

                function Wait-EdgeWorkerGone {
                    param([int]$Seconds = 90)
                    $waitUntil = [DateTime]::UtcNow.AddSeconds($Seconds)
                    while ([DateTime]::UtcNow -lt $waitUntil) {
                        if ((Get-EdgeWorkerProcesses).Count -eq 0) { return $true }
                        Start-Sleep -Milliseconds 500
                    }
                    return $false
                }

                # The catalog as the real one-shot worker serves it: the request line goes over
                # the same JSON-lines stdin/stdout protocol the application speaks, to the same
                # staged interpreter and worker script the launched app uses.
                function Invoke-EdgeCatalogProbe {
                    param([string]$AppDir, [int]$Seconds = 180)
                    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
                    $startInfo.FileName = (Join-Path $AppDir 'runtime/edge/python.exe')
                    $startInfo.Arguments = '-I -X utf8 "workers\edge\worker.py"'
                    $startInfo.WorkingDirectory = $AppDir
                    $startInfo.UseShellExecute = $false
                    $startInfo.RedirectStandardInput = $true
                    $startInfo.RedirectStandardOutput = $true
                    $startInfo.RedirectStandardError = $true
                    $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
                    $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
                    $probeProcess = [System.Diagnostics.Process]::Start($startInfo)
                    try {
                        $probeDeadline = [DateTime]::UtcNow.AddSeconds($Seconds)
                        $readLine = {
                            param([System.Diagnostics.Process]$Process, [DateTime]$Limit)
                            $remaining = [int]($Limit - [DateTime]::UtcNow).TotalMilliseconds
                            if ($remaining -le 0) { throw 'edge catalog probe timed out reading the protocol stream.' }
                            $task = $Process.StandardOutput.ReadLineAsync()
                            if (-not $task.Wait($remaining)) { throw 'edge catalog probe timed out reading the protocol stream.' }
                            return $task.Result
                        }
                        $handshake = & $readLine $probeProcess $probeDeadline
                        if ($handshake -notmatch '"event":\s*"started"') { throw "edge catalog probe handshake unexpected: $handshake" }
                        $probeProcess.StandardInput.WriteLine('{"protocol":1,"id":"smoke-catalog","op":"catalog"}')
                        $probeProcess.StandardInput.Flush()
                        while ($true) {
                            $line = & $readLine $probeProcess $probeDeadline
                            $event = $line | ConvertFrom-Json
                            if ($event.event -eq 'done') {
                                $voices = @($event.voices)
                                $available = @($voices | Where-Object { ($null -eq $_.Status) -or ($_.Status -eq 'GA') } | ForEach-Object { [string]$_.ShortName })
                                return [ordered]@{
                                    voiceCount = $voices.Count
                                    availableCount = $available.Count
                                    availableShortNames = $available
                                    sourceRevision = [string]$event.source_revision
                                }
                            }
                            if ($event.event -eq 'error') { throw "edge catalog probe failed: $($event.category): $($event.message)" }
                        }
                    } finally {
                        try {
                            $probeProcess.StandardInput.Close()
                            if (-not $probeProcess.WaitForExit(15000)) { $probeProcess.Kill() }
                        } catch { }
                        $probeProcess.Dispose()
                    }
                }

                $window = Get-MainWindow
                $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
                Save-Shot $window 'edge-preview-main-window'
                Import-EpubThroughPicker $window $job.BookStem

                $renderDevicePresent = [StoneTextSmoke.AudioMeter]::HasRenderDevice()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'media-device'; renderDevicePresent = $renderDevicePresent })

                # (a) Live catalog through the application's real provider path: one refresh,
                # then the rendered rows are the normalized catalog records.
                Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'casting-refresh-clicked' })
                $uiVoiceIds = Wait-CastingRows $mainHwnd
                $staleElement = ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)).FindFirst(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingStaleNotice')))
                $staleNotice = if ($null -ne $staleElement) { [string]$staleElement.Current.Name } else { '' }
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'edge-preview-casting-rows'

                $catalogProbe = Invoke-EdgeCatalogProbe -AppDir $job.AppDir
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'live-catalog'
                    uiRowCount = $uiVoiceIds.Count
                    uiVoiceIds = @($uiVoiceIds | Select-Object -First 20)
                    workerVoiceCount = $catalogProbe.voiceCount
                    workerAvailableCount = $catalogProbe.availableCount
                    sourceRevision = $catalogProbe.sourceRevision
                    staleNotice = $staleNotice
                })

                $preferred = @('en-US-GuyNeural', 'en-US-AriaNeural', 'en-US-JennyNeural')
                $pool = @($preferred | Where-Object { $catalogProbe.availableShortNames -contains $_ })
                foreach ($candidate in $catalogProbe.availableShortNames) {
                    if ($pool.Count -ge 3) { break }
                    if ($pool -notcontains $candidate) { $pool += $candidate }
                }
                if ($pool.Count -lt 3) { throw 'catalog has fewer than three available voices for the preview phases.' }
                $voiceA = $pool[0]
                $voiceB = $pool[1]
                $voiceC = $pool[2]

                $workRoot = @(Get-ChildItem (Join-Path $job.DataRoot 'work') -Directory)[0].FullName
                $previewDir = Join-Path $workRoot 'preview'

                # (c1) Real cancellation: click A, prove A's one-shot worker is live, then click
                # B immediately so A's in-flight synthesis is cancelled through the provider's
                # real async path.
                Invoke-CastingRowPlay $mainHwnd $voiceA
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-a-clicked'; voiceId = $voiceA })
                $workersA = Wait-EdgeWorkerAlive -AppDir $job.AppDir
                $aPids = @($workersA | ForEach-Object { [int]($_ -replace ':.*', '') })
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-a-worker-running'; workers = $workersA })
                $namesWhenCancelQueued = Get-PreviewFileNames $previewDir
                Invoke-CastingRowPlay $mainHwnd $voiceB
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-b-clicked-immediately'; voiceId = $voiceB })

                $bFile = $null
                $namesAfterBCancelSettled = $null
                $commitUntil = [DateTime]::UtcNow.AddSeconds(120)
                while ([DateTime]::UtcNow -lt $commitUntil) {
                    if ($null -eq $namesAfterBCancelSettled) { $namesAfterBCancelSettled = Get-PreviewFileNames $previewDir }
                    $failureLines = Read-PreviewFailureDialog
                    if ($null -ne $failureLines) { throw ('preview failure dialog: ' + ($failureLines -join ' | ')) }
                    $committed = @(Get-ChildItem $previewDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "preview-*-$voiceB.mp3" })
                    if ($committed.Count -ge 1) { $bFile = $committed[0]; break }
                    Start-Sleep -Milliseconds 100
                }
                if ($null -eq $bFile) { throw "preview B ($voiceB) never committed an MP3." }
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'edge-preview-playing'
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'preview-b-playback'
                    voiceId = $voiceB
                    file = $bFile.Name
                    bytes = $bFile.Length
                })

                $aWorkerExited = Wait-ProcessIdsGone $aPids 90
                $aNamesLeft = @(Get-PreviewFileNames $previewDir | Where-Object { $_ -like "preview-*-$voiceA*" })
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'cancel-preview'
                    voiceId = $voiceA
                    aWorkerPids = $aPids
                    aWorkerSeen = $true
                    aCommittedBeforeCancelClick = ((@($namesWhenCancelQueued | Where-Object { $_ -like "preview-*-$voiceA.mp3" })).Count -gt 0)
                    aPartOrOutputLeft = ($aNamesLeft.Count -gt 0)
                    aNamesLeft = $aNamesLeft
                    aWorkerExited = $aWorkerExited
                    bVoiceId = $voiceB
                    bCommitted = $true
                    filesWhenCancelQueued = $namesWhenCancelQueued
                    filesAfterBCancelSettled = $namesAfterBCancelSettled
                })

                # (e) The committed output format: MP3 frame walk through the production
                # measurement code (worker.measure_mp3) plus a first-header parse, and exact
                # size/duration arithmetic. The repo stages no pinned ffprobe; bundled FFmpeg
                # arrives with the Opus export slice, so the probe method is stated honestly.
                $formatProbeSource = @'
import json, os, sys
sys.path.insert(0, os.environ["SMOKE_WORKER_DIR"])
import worker
path = os.environ["SMOKE_MP3"]
frames, duration = worker.measure_mp3(path)
size = os.path.getsize(path)
header = {}
with open(path, "rb") as audio:
    data = audio.read(64 * 1024)
for index in range(len(data) - 4):
    if data[index] == 0xFF and (data[index + 1] & 0xE0) == 0xE0:
        b1, b2, b3 = data[index + 1], data[index + 2], data[index + 3]
        version = worker.MPEG_VERSION_BITS.get(str((b1 >> 3) & 0x03))
        layer = (b1 >> 1) & 0x03
        rate_index = (b2 >> 2) & 0x03
        if version and layer == 1 and rate_index != 3:
            header = {
                "mpegVersion": version,
                "bitrateBps": worker.MPEG_BITRATE_KBPS["1" if version == "1" else "2"][b2 >> 4] * 1000,
                "sampleRateHz": worker.MPEG_SAMPLE_RATES[version][rate_index],
                "channelMode": "mono" if ((b3 >> 6) & 0x03) == 3 else "stereo",
            }
        break
print(json.dumps({
    "bytes": size,
    "frames": frames,
    "durationSeconds": round(duration, 3),
    "arithmeticBitrateBps": int(size * 8 / duration) if duration > 0 else 0,
    "header": header,
}))
'@
                $formatProbe = Invoke-RuntimeProbe -RuntimeDir (Join-Path $job.AppDir 'runtime/edge') `
                    -Script $formatProbeSource -ScriptName 'edge-format' `
                    -Environment @{
                        SMOKE_WORKER_DIR = (Join-Path $job.AppDir 'workers/edge')
                        SMOKE_MP3 = $bFile.FullName
                    }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'format-probe'
                    method = 'MP3 frame walk (worker.measure_mp3) plus first-header parse through the staged runtime/edge interpreter; bitrate from exact size/duration arithmetic'
                    ffprobeStaged = (Test-Path (Join-Path $job.AppDir 'runtime/ffmpeg/ffprobe.exe'))
                    file = $bFile.Name
                    bytes = [long]$formatProbe.bytes
                    frames = [int]$formatProbe.frames
                    durationSeconds = [double]$formatProbe.durationSeconds
                    arithmeticBitrateBps = [int]$formatProbe.arithmeticBitrateBps
                    headerBitrateBps = [int]$formatProbe.header.bitrateBps
                    headerSampleRateHz = [int]$formatProbe.header.sampleRateHz
                    headerChannelMode = [string]$formatProbe.header.channelMode
                    headerMpegVersion = [string]$formatProbe.header.mpegVersion
                })

                # (c2) Close-before-delete file release: B is playing; clicking C stops it,
                # closes the player so the file is released, deletes it, then commits C.
                $namesBeforeC = Get-PreviewFileNames $previewDir
                $bPresentBeforeC = ((@($namesBeforeC | Where-Object { $_ -like "preview-*-$voiceB.mp3" })).Count -gt 0)
                Invoke-CastingRowPlay $mainHwnd $voiceC
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-c-clicked'; voiceId = $voiceC; filesBefore = $namesBeforeC })
                $cFile = $null
                $bGone = $false
                $releaseUntil = [DateTime]::UtcNow.AddSeconds(180)
                while ([DateTime]::UtcNow -lt $releaseUntil) {
                    $failureLines = Read-PreviewFailureDialog
                    if ($null -ne $failureLines) { throw ('preview failure dialog: ' + ($failureLines -join ' | ')) }
                    $lateA = @(Get-PreviewFileNames $previewDir | Where-Object { $_ -like "preview-*-$voiceA.mp3" })
                    if ($lateA.Count -gt 0) { throw "late commit of cancelled preview A: $($lateA -join ', ')" }
                    $names = Get-PreviewFileNames $previewDir
                    if ((@($names | Where-Object { $_ -like "preview-*-$voiceB.mp3" })).Count -eq 0) { $bGone = $true }
                    $committed = @(Get-ChildItem $previewDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "preview-*-$voiceC.mp3" })
                    if ($committed.Count -ge 1 -and $bGone) { $cFile = $committed[0]; break }
                    Start-Sleep -Milliseconds 100
                }
                if ($null -eq $cFile -or -not $bGone) { throw 'previous preview file was not released after the close, or the replacement preview never committed.' }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'release-previous-preview'
                    previousVoiceId = $voiceB
                    previousFilePresent = $bPresentBeforeC
                    previousFileDeleted = $bGone
                    newVoiceId = $voiceC
                    newFileCommitted = $true
                    newFileBytes = $cFile.Length
                    filesAfter = (Get-PreviewFileNames $previewDir)
                })

                Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; workerGone = (Wait-EdgeWorkerGone 90) })

                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })

                # (d) PCM WAV through the production player class, hosted by this smoke process:
                # the committed 24 kHz mono 16-bit fixture, MediaOpened plus positive duration,
                # position advancement while playing, and the honest audible-device situation.
                $wavFixture = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tests/fixtures/audio/preview-fixture.wav'
                if (-not (Test-Path $wavFixture)) { throw "committed WAV fixture missing: $wavFixture" }
                $wavCopy = Join-Path $smokeTemp "preview-fixture-$PID.wav"
                Copy-Item $wavFixture $wavCopy -Force
                $script:wavOpened = $false
                $script:wavFailed = ''
                $wavPlayer = New-Object System.Windows.Media.MediaPlayer
                $wavPlayer.add_MediaOpened({ $script:wavOpened = $true })
                $wavPlayer.add_MediaFailed({ param($sender, $args) $script:wavFailed = $args.ErrorException.Message })
                $emptyAction = [Action]{ }
                $pump = {
                    [void][System.Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke(
                        $emptyAction, [System.Windows.Threading.DispatcherPriority]::Background)
                }
                try {
                    $wavPlayer.Open((New-Object System.Uri($wavCopy)))
                    $wavOpenUntil = [DateTime]::UtcNow.AddSeconds(30)
                    while ([DateTime]::UtcNow -lt $wavOpenUntil -and -not $script:wavOpened) {
                        & $pump
                        Start-Sleep -Milliseconds 50
                    }
                    $wavDuration = 0.0
                    if ($script:wavOpened -and $wavPlayer.NaturalDuration.HasTimeSpan) {
                        $wavDuration = $wavPlayer.NaturalDuration.TimeSpan.TotalSeconds
                    }
                    $maxPosition = [TimeSpan]::Zero
                    if ($script:wavOpened) {
                        $wavPlayer.Position = [TimeSpan]::Zero
                        $wavPlayer.Play()
                        $wavPlayUntil = [DateTime]::UtcNow.AddSeconds(3)
                        while ([DateTime]::UtcNow -lt $wavPlayUntil) {
                            & $pump
                            if ($wavPlayer.Position -gt $maxPosition) { $maxPosition = $wavPlayer.Position }
                            Start-Sleep -Milliseconds 40
                        }
                        $wavPlayer.Stop()
                    }
                } finally {
                    $wavPlayer.Close()
                    Remove-Item $wavCopy -Force -ErrorAction SilentlyContinue
                    $script:wavCopyReleased = (-not (Test-Path $wavCopy))
                }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'wav-playback'
                    mediaOpened = $script:wavOpened
                    durationSeconds = $wavDuration
                    maxPositionSeconds = $maxPosition.TotalSeconds
                    positionAdvanced = ($maxPosition.Ticks -gt 0)
                    mediaFailed = $script:wavFailed
                    copyReleasedAfterClose = $script:wavCopyReleased
                    playerHost = 'smoke worker process hosting System.Windows.Media.MediaPlayer (the production preview player class)'
                    fixture = 'tests/fixtures/audio/preview-fixture.wav (24 kHz mono 16-bit PCM), copied into the smoke temp'
                })
            }
            'CastingManual' {
                # The casting-phase UIA helpers (Find-ElementById through Set-FixtureMode) live
                # at worker scope above the switch, shared with the CastingAutomatic case.

                $window = Get-MainWindow
                $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-main-empty'
                Import-EpubThroughPicker $window $job.BookStem

                # Narrator and unknown speaker exist before any analysis; no character yet.
                $readyBefore = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-analysis'; text = $readyBefore })

                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
                $workers = Wait-WorkerPythonAlive
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

                # Wait for the ranked review to stabilize (two identical reads), then merge
                # every character row into one so the cast is completable with the fixture's
                # five assignable voices regardless of how many rows the model ranked.
                $rows = $null
                $previousRows = ''
                while ([DateTime]::UtcNow -lt $deadline) {
                    $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
                    $names = Get-ReviewRowsOnce $liveWindow
                    $joined = $names -join "`n"
                    if ($names.Count -ge 1 -and $joined -eq $previousRows) { $rows = $names; break }
                    $previousRows = $joined
                    Start-Sleep -Seconds 3
                }
                if ($null -eq $rows) { throw 'Review rows never stabilized.' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; rows = $rows })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-review-rows'

                $analysisRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-row-state'; count = $analysisRows.Count })
                $mergedRows = $analysisRows
                if ($analysisRows.Count -ge 2) {
                    foreach ($row in $analysisRows) { Set-ReviewRowSelected $mainHwnd $row.rowId $true }
                    $gates = Wait-EditButtonState $mainHwnd $false $true
                    Add-EvidenceStep -Steps $steps -Step (@{ step = 'merge-gates'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })
                    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
                    $mergedRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -eq 1 }
                }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'review-merged'
                    rowsBefore = $analysisRows.Count
                    rowsAfter = $mergedRows.Count
                    survivorId = $(if ($mergedRows.Count -ge 1) { [string]$mergedRows[0].characterId } else { '' })
                })
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone 90) })

                # The cast: narrator + unknown speaker always, the merged survivor as the
                # character role.
                $roleIds = @()
                while ([DateTime]::UtcNow -lt $deadline) {
                    $roleIds = Get-RoleRowIds $mainHwnd
                    if ($roleIds.Count -ge 3) { break }
                    Start-Sleep -Milliseconds 400
                }
                if ($roleIds.Count -lt 3) { throw "expected at least three cast role rows, found $($roleIds.Count)." }
                $narratorId = 'CastingRoleRow:narrator'
                $unknownId = 'CastingRoleRow:unknown-speaker'
                $characterId = @($roleIds | Where-Object { $_ -ne $narratorId -and $_ -ne $unknownId })[0]
                # The role row's label text does not surface as a UIA Name; the merged
                # survivor's display name is the same workflow value the picker title shows.
                $characterName = if ($mergedRows.Count -ge 1 -and $mergedRows[0].parsed) { [string]$mergedRows[0].parsed.name } else { '' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRowId = $characterId; characterName = $characterName })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-roles'

                $readyNoCatalog = Read-ReadinessText $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-catalog'; text = $readyNoCatalog })

                Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
                Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
                $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0 }
                $staleAfterFresh = Read-StaleNotice $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'catalog-fresh'
                    uiVoiceIds = $freshIds
                    staleNotice = $staleAfterFresh
                    readiness = (Read-ReadinessText $mainHwnd)
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-catalog-fresh'

                # Narrator takes the US voice.
                Select-RoleRow $mainHwnd $narratorId
                $pickerTitle = Wait-PickerTitle $mainHwnd 'Narrator'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-picker'; title = $pickerTitle })
                Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
                $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId 'en-US-AriaNeural (edge)'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; assignment = $narratorAssignment })

                # Unknown speaker takes the UK male voice.
                Select-RoleRow $mainHwnd $unknownId
                $pickerTitle = Wait-PickerTitle $mainHwnd 'Unknown speaker'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-picker'; title = $pickerTitle })
                Invoke-CastingRowSelect $mainHwnd 'en-GB-RyanNeural'
                $unknownAssignment = Wait-RoleAssignment $mainHwnd $unknownId 'en-GB-RyanNeural (edge)'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; assignment = $unknownAssignment })

                # Reservation: the narrator's Aria is crossed out and unselectable for the
                # unknown speaker. The strikethrough is the visual rendering; the observable
                # contract is the disabled select control plus the refused selection.
                $reservation = Attempt-SelectReservedRow $mainHwnd 'en-US-AriaNeural'
                $ariaAfter = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
                $ryanAfter = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
                $unknownAfter = Get-RoleRowState $mainHwnd $unknownId
                $reservation.ownerVoiceId = 'en-GB-RyanNeural'
                $reservation.ownerStillChecked = [bool]$ryanAfter.checked
                $reservation.attemptedStillUnchecked = -not [bool]$ariaAfter.checked
                $reservation.assignmentUnchanged = ([string]$unknownAfter.assignment -eq 'en-GB-RyanNeural (edge)')
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'reservation-attempt'; state = $reservation })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-reserved-crossing'

                # The container-level select moves the ListBox selection even for a pick the
                # workflow refused: the assignment stays with the saved voice while the visual
                # selection rests on the attempted row until the next selection change. A role
                # switch round-trip rebuilds the picker rows, so the post-round-trip checkbox
                # states are the honest per-role view; both readings are recorded.
                Select-RoleRow $mainHwnd $narratorId
                Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
                Select-RoleRow $mainHwnd $unknownId
                Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
                $ariaClean = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
                $ryanClean = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
                $reservation.ariaUncheckedAfterRoleRoundTrip = -not [bool]$ariaClean.checked
                $reservation.ryanCheckedAfterRoleRoundTrip = [bool]$ryanClean.checked
                $reservation.ariaStillDisabled = -not [bool]$ariaClean.checkboxEnabled
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'reservation-clean-state'
                    ariaUnchecked = $reservation.ariaUncheckedAfterRoleRoundTrip
                    ryanChecked = $reservation.ryanCheckedAfterRoleRoundTrip
                    ariaStillDisabled = $reservation.ariaStillDisabled
                })

                # Character role: set the casting preference, then take an Other-accent voice,
                # which requires broadening the default US+UK filter first.
                Select-RoleRow $mainHwnd $characterId
                $pickerTitle = Wait-PickerTitle $mainHwnd $characterName
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-picker'; title = $pickerTitle })
                Set-RolePreference $mainHwnd $characterId 'Female'
                Start-Sleep -Milliseconds 500
                $preferenceSet = ([string](Get-RoleRowState $mainHwnd $characterId).preference)
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-preference'; set = 'Female'; readback = $preferenceSet })

                Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
                $otherOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 3 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'filter-other-on'; uiVoiceIds = $otherOnIds })
                Invoke-CastingRowSelect $mainHwnd 'en-AU-NatashaNeural'
                $characterAssignment = Wait-RoleAssignment $mainHwnd $characterId 'en-AU-NatashaNeural (edge)'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-assigned'; assignment = $characterAssignment })

                # All roles hold distinct voices against a fresh catalog: the cast is ready.
                $readyFirst = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'first-ready'; readinessText = $readyFirst })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-ready-first'

                # Narrowing the filter hides only unowned off-filter rows: the UK shutdown
                # drops the unowned deprecated Sonia but keeps both reserved voices visible
                # (and unselectable — they are reserved for other roles, so they read
                # unchecked and disabled for the active character), and the readiness verdict
                # is untouched.
                Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
                $ukOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'en-GB-SoniaNeural') -and @($ids -contains 'en-GB-RyanNeural') -and @($ids -contains 'en-US-AriaNeural') }
                $ryanUkOff = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
                $ariaUkOff = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
                $readinessUkOff = Read-ReadinessText $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'filter-uk-off'
                    uiVoiceIds = $ukOffIds
                    soniaHidden = (@($ukOffIds) -notcontains 'en-GB-SoniaNeural')
                    ryanKeptVisible = [bool]$ryanUkOff.present
                    ariaKeptVisible = [bool]$ariaUkOff.present
                    ryanUnselectable = -not [bool]$ryanUkOff.checkboxEnabled
                    ariaUnselectable = -not [bool]$ariaUkOff.checkboxEnabled
                    readinessUnchanged = ($readinessUkOff -eq 'The cast is ready.')
                })
                Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
                $ukOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
                $ukOnNatasha = Get-CastingRowState $mainHwnd 'en-AU-NatashaNeural'
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'filter-uk-on'
                    uiVoiceIds = $ukOnIds
                    soniaRestored = (@($ukOnIds) -contains 'en-GB-SoniaNeural')
                    ownChoiceStillChecked = [bool]$ukOnNatasha.checked
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-filter-uk-off'

                # Out-of-filter saved choice: switching Other accents off hides the unowned
                # off-filter voices but keeps the character's own choice selected and counted.
                Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $false
                $otherOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'de-DE-KatjaNeural') -and @($ids -notcontains 'xx-XX-NoGenderNeural') -and @($ids -contains 'en-AU-NatashaNeural') }
                $natashaOtherOff = Get-CastingRowState $mainHwnd 'en-AU-NatashaNeural'
                $characterOtherOff = Get-RoleRowState $mainHwnd $characterId
                $readinessOtherOff = Read-ReadinessText $mainHwnd
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'filter-other-off'
                    uiVoiceIds = $otherOffIds
                    ownChoiceKept = [bool]$natashaOtherOff.checked
                    assignmentRetained = ([string]$characterOtherOff.assignment -eq 'en-AU-NatashaNeural (edge)')
                    readinessUnchanged = ($readinessOtherOff -eq 'The cast is ready.')
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-filter-other-off'

                # Outage: the fixture dispatches catalog-outage on the next spawn, so the
                # refresh keeps the last catalog stale-marked, blocks readiness, and keeps
                # every choice and reservation visible.
                Set-FixtureMode 'catalog-outage' -StepName 'fixture-mode-set-outage'
                Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
                $outageReady = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
                $outageStale = ''
                $outageAssignments = $null
                $outageRows = $null
                $ariaOutage = $null
                while ([DateTime]::UtcNow -lt $deadline) {
                    $outageStale = Read-StaleNotice $mainHwnd
                    if ($outageStale.Length -gt 0) { break }
                    Start-Sleep -Milliseconds 400
                }
                if ($outageStale.Length -eq 0) { throw "stale notice never appeared after the outage refresh (readiness: '$outageReady')." }
                $outageAssignments = [ordered]@{
                    narrator = [string](Get-RoleRowState $mainHwnd $narratorId).assignment
                    unknown = [string](Get-RoleRowState $mainHwnd $unknownId).assignment
                    character = [string](Get-RoleRowState $mainHwnd $characterId).assignment
                }
                $outageRows = Get-CastingRowIds $mainHwnd
                $ariaOutage = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'stale-outage'
                    staleNotice = $outageStale
                    readinessText = $outageReady
                    assignments = $outageAssignments
                    uiVoiceIds = $outageRows
                    reservedStillBlocked = [bool]$ariaOutage.checkboxEnabled -eq $false
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-stale-outage'

                # Recovery: catalog-ok again, the refresh lands fresh, the stale notice
                # clears, and readiness completes to the ready verdict.
                Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-restored'
                Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
                $restoredIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
                $restoreStale = ''
                while ([DateTime]::UtcNow -lt $deadline) {
                    $restoreStale = Read-StaleNotice $mainHwnd
                    if ($restoreStale.Length -eq 0) { break }
                    Start-Sleep -Milliseconds 400
                }
                $restoredReady = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
                $preferenceFinal = ([string](Get-RoleRowState $mainHwnd $characterId).preference)
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'restored-ready'
                    uiVoiceIds = $restoredIds
                    staleNotice = $restoreStale
                    readinessText = $restoredReady
                    preferenceReadback = $preferenceFinal
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-ready-final'

                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
            }
            'CastingAutomatic' {
                # Sibling of CastingManual over the same hoisted helpers and fixture catalog:
                # the engine's automatic pass, its blocking surface, narrator takeover of an
                # automatically held voice, and recast determinism.
                function Get-RoleProvenance {
                    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
                    $row = Find-ElementById $MainHwnd $RoleAutoId
                    if ($null -eq $row) { return '' }
                    $provCondition = New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProvenance')
                    $prov = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $provCondition)
                    if ($null -eq $prov) { return '' }
                    return [string]$prov.Current.Name
                }

                function Read-AutoCastCountText {
                    param([IntPtr]$MainHwnd)
                    $element = Find-ElementById $MainHwnd 'CastingAutoCastCount'
                    if ($null -eq $element) { return '' }
                    return [string]$element.Current.Name
                }

                function Read-AutoCastBlockedText {
                    param([IntPtr]$MainHwnd)
                    $element = Find-ElementById $MainHwnd 'CastingAutoCastBlocked'
                    if ($null -eq $element) { return '' }
                    return [string]$element.Current.Name
                }

                # Full observable state of every role row plus the two standing TextBlocks.
                function Get-AutoCastState {
                    param([IntPtr]$MainHwnd)
                    $roles = @()
                    foreach ($roleId in (Get-RoleRowIds $MainHwnd)) {
                        $state = Get-RoleRowState $MainHwnd $roleId
                        $roles += [ordered]@{
                            roleId = $roleId
                            assignment = [string]$state.assignment
                            problem = [string]$state.problem
                            provenance = (Get-RoleProvenance $MainHwnd $roleId)
                        }
                    }
                    return [ordered]@{
                        roles = $roles
                        countText = (Read-AutoCastCountText $MainHwnd)
                        blockedText = (Read-AutoCastBlockedText $MainHwnd)
                    }
                }

                # Settles when the full state satisfies the predicate on two consecutive reads,
                # so a transient mid-optimization sample can never be recorded as final.
                function Wait-AutoCastState {
                    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
                    $previousOk = $false
                    while ([DateTime]::UtcNow -lt $deadline) {
                        $state = Get-AutoCastState $MainHwnd
                        $ok = [bool](& $Predicate $state)
                        if ($ok -and $previousOk) { return $state }
                        $previousOk = $ok
                        $failureLines = Read-AppDialogLines
                        if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
                        Start-Sleep -Milliseconds 400
                    }
                    throw 'automatic casting state never settled into the expected value.'
                }

                # Stable full-vector key: equal keys mean equal casts.
                function Get-AutoVectorKey {
                    param($State)
                    return (@($State.roles) | ForEach-Object { '{0}={1}|{2}' -f $_.roleId, $_.assignment, $_.provenance } | Sort-Object) -join "`n"
                }

                $window = Get-MainWindow
                $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-main-empty'
                Import-EpubThroughPicker $window $job.BookStem

                # The real offline BookNLP analysis must finish and the worker exit before any
                # casting step (workerExitedBeforeCasting proof).
                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
                $workers = Wait-WorkerPythonAlive
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

                $reviewRows = $null
                $previousRows = ''
                while ([DateTime]::UtcNow -lt $deadline) {
                    $rows = Read-ReviewRowState $mainHwnd
                    $joined = (@($rows | ForEach-Object { $_.summary }) -join "`n")
                    if ($rows.Count -ge 1 -and $joined -eq $previousRows) { $reviewRows = $rows; break }
                    $previousRows = $joined
                    Start-Sleep -Seconds 3
                }
                if ($null -eq $reviewRows) { throw 'Review rows never stabilized.' }
                $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; names = $reviewNames; summaries = @($reviewRows | ForEach-Object { $_.summary }) })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-review-rows'
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone 90) })

                # The cast roles: narrator + unknown speaker + one row per ranked cluster. The
                # review rows rank in the same order the casting view lists the roles, and the
                # picker title proves each pairing through the shared display name.
                $narratorId = 'CastingRoleRow:narrator'
                $unknownId = 'CastingRoleRow:unknown-speaker'
                $specialIds = @($narratorId, $unknownId)
                $roleIds = @()
                while ([DateTime]::UtcNow -lt $deadline) {
                    $roleIds = Get-RoleRowIds $mainHwnd
                    if ($roleIds.Count -ge 3) { break }
                    Start-Sleep -Milliseconds 400
                }
                if ($roleIds.Count -lt 3) { throw "expected at least three cast role rows, found $($roleIds.Count)." }
                $characterIds = @($roleIds | Where-Object { $_ -notin $specialIds })
                if ($characterIds.Count -ne $reviewNames.Count -or @($reviewNames | Where-Object { -not $_ }).Count -gt 0) {
                    throw "character role rows ($($characterIds.Count)) do not pair with ranked clusters [$($reviewNames -join '|')]."
                }
                $characterNames = @()
                for ($index = 0; $index -lt $characterIds.Count; $index++) {
                    Select-RoleRow $mainHwnd $characterIds[$index]
                    [void](Wait-PickerTitle $mainHwnd $reviewNames[$index])
                    $characterNames += $reviewNames[$index]
                }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRoleIds = $characterIds; characterNames = $characterNames })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-roles'

                Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
                Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
                $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0 }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'catalog-fresh'; uiVoiceIds = $freshIds; readiness = (Read-ReadinessText $mainHwnd) })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-catalog-fresh'

                # count-before: the standing text names how many roles the pass will fill.
                $countText = [string](Wait-AutoCastState $mainHwnd { param($state) $state.countText -match 'Auto cast will fill (\d+) characters?' }).countText
                if ($countText -notmatch 'Auto cast will fill (\d+) characters?') { throw "auto cast count text unexpected: '$countText'" }
                $fillCount = [int]$Matches[1]
                if ($fillCount -le 0) { throw "auto cast fill count is not positive: '$countText'" }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'count-before'; text = $countText; fillCount = $fillCount })

                # First pass under the current (default US+UK) checkboxes: every character row
                # lands automatic, narrator and unknown speaker stay 'not chosen', no blocks.
                Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
                $firstPass = Wait-AutoCastState $mainHwnd {
                    param($state)
                    $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
                    $specials = @($state.roles | Where-Object { $_.roleId -in $specialIds })
                    ($characters.Count -gt 0) -and
                    (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
                    (@($specials | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 2) -and
                    ($state.blockedText -eq '')
                }
                $firstCharacters = @($firstPass.roles | Where-Object { $_.roleId -in $characterIds })
                $firstFilled = @($firstCharacters | Where-Object { $_.provenance -eq 'automatic' }).Count
                $firstPassCountText = [string]$firstPass.countText
                $countConsistent = ($firstPassCountText -match 'Auto cast will fill (\d+) characters?') -and ([int]$Matches[1] -eq $firstFilled) -and ($firstFilled -eq $fillCount)
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'first-pass'
                    roles = $firstPass.roles
                    blockedText = [string]$firstPass.blockedText
                    countText = $firstPassCountText
                    filledCount = $firstFilled
                    everyCharacterAutomatic = ($firstFilled -eq $firstCharacters.Count)
                    specialRolesNotChosen = ((@($firstPass.roles | Where-Object { $_.roleId -in $specialIds -and $_.assignment -eq 'not chosen' }).Count) -eq 2)
                    countConsistent = $countConsistent
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-first-pass'

                # Blocked pass: the Other-only pool holds no Male voice, so the engine must
                # block exactly that character and name all three remedies. The picker keeps
                # the active role's own choice visible out of filter, so the narrowing read
                # needs a role with no assignment: the narrator (automatic holdings never
                # reserve, so no other row is held either).
                Select-RoleRow $mainHwnd $narratorId
                [void](Wait-PickerTitle $mainHwnd 'Narrator')
                Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $false
                Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
                Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
                $otherOnlyIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 0 }
                $blockedRoleId = $characterIds[0]
                Set-RolePreference $mainHwnd $blockedRoleId 'Male'
                Start-Sleep -Milliseconds 500
                Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
                $blockedState = Wait-AutoCastState $mainHwnd { param($state) ([string]$state.blockedText).Length -gt 0 }
                $blockedText = [string]$blockedState.blockedText
                $blockedRow = @($blockedState.roles | Where-Object { $_.roleId -eq $blockedRoleId })[0]
                $remedies = @('Broaden the accent filter.', 'Change the casting preference.', 'Change a manual voice reservation.')
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'blocked-rows'
                    uiVoiceIds = $otherOnlyIds
                    preference = 'Male'
                    blockedRoleId = $blockedRoleId
                    blockedCharacterName = $characterNames[0]
                    blockedText = $blockedText
                    nonEmpty = ($blockedText.Length -gt 0)
                    namesCharacter = $blockedText.Contains([string]$characterNames[0])
                    remediesComplete = (@($remedies | Where-Object { $blockedText.Contains($_) }).Count -eq 3)
                    rowNotChosen = ([string]$blockedRow.assignment -eq 'not chosen')
                    rowHasProblem = ([string]$blockedRow.problem).Length -gt 0
                    roles = $blockedState.roles
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-blocked'

                # Restore: the full accent pool, the preference back to Unrestricted, and a
                # clean wide-pool automatic vector to run the takeover from.
                Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $true
                Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
                Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
                $wideIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural', 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 6 }
                Set-RolePreference $mainHwnd $blockedRoleId 'Unrestricted'
                Start-Sleep -Milliseconds 500
                Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
                $wideState = Wait-AutoCastState $mainHwnd {
                    param($state)
                    $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
                    ($characters.Count -gt 0) -and
                    (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
                    ($state.blockedText -eq '')
                }
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'wide-pool'; uiVoiceIds = $wideIds; roles = $wideState.roles; blockedText = [string]$wideState.blockedText })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-wide-pool'

                # Takeover: the narrator takes a voice an automatic character holds. The picker
                # row stays selectable (automatic holdings never reserve), the holder relocates
                # immediately, and every other row keeps its voice.
                $holderRole = @($wideState.roles | Where-Object { $_.roleId -in $characterIds })[0]
                $heldVoice = ([string]$holderRole.assignment) -replace '\s+\([^)]+\)$', ''
                if ($heldVoice -eq [string]$holderRole.assignment) { throw "cannot parse a voice id from assignment '$($holderRole.assignment)'." }
                Select-RoleRow $mainHwnd $narratorId
                [void](Wait-PickerTitle $mainHwnd 'Narrator')
                $pickerRow = Get-CastingRowState $mainHwnd $heldVoice
                if ($null -eq $pickerRow) { throw "picker row for '$heldVoice' not reachable for the narrator." }
                Invoke-CastingRowSelect $mainHwnd $heldVoice
                $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId "$heldVoice (edge)"
                $holderAfter = $null
                $relocateUntil = [DateTime]::UtcNow.AddSeconds(15)
                while ([DateTime]::UtcNow -lt $relocateUntil) {
                    $candidate = Get-RoleRowState $mainHwnd $holderRole.roleId
                    if ([string]$candidate.assignment -ne [string]$holderRole.assignment) { $holderAfter = $candidate; break }
                    Start-Sleep -Milliseconds 300
                }
                if ($null -eq $holderAfter) { throw "holder role '$($holderRole.roleId)' never relocated off '$heldVoice'." }
                $afterState = Get-AutoCastState $mainHwnd
                $beforeAssignments = [ordered]@{}
                foreach ($role in $wideState.roles) { $beforeAssignments[[string]$role.roleId] = [string]$role.assignment }
                $afterAssignments = [ordered]@{}
                foreach ($role in $afterState.roles) { $afterAssignments[[string]$role.roleId] = [string]$role.assignment }
                $othersKept = $true
                foreach ($roleId in $beforeAssignments.Keys) {
                    if ($roleId -eq $narratorId -or $roleId -eq [string]$holderRole.roleId) { continue }
                    if ($afterAssignments[$roleId] -ne $beforeAssignments[$roleId]) { $othersKept = $false }
                }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'takeover'
                    voiceId = $heldVoice
                    narratorBefore = [string]$beforeAssignments[$narratorId]
                    narratorAssignment = $narratorAssignment
                    holderRoleId = [string]$holderRole.roleId
                    holderBefore = [string]$holderRole.assignment
                    holderAfter = [string]$holderAfter.assignment
                    holderChanged = ([string]$holderAfter.assignment -ne [string]$holderRole.assignment)
                    holderStillAutomatic = ((Get-RoleProvenance $mainHwnd $holderRole.roleId) -eq 'automatic')
                    othersKept = $othersKept
                    pickerRowSelectable = [bool]$pickerRow.checkboxEnabled
                    rolesBefore = $wideState.roles
                    rolesAfter = $afterState.roles
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-takeover'

                # Recast: manual choices stay fixed, automatics re-optimize, and a repeat is
                # identical (the engine is deterministic; recast never reshuffles).
                Invoke-ButtonById $mainHwnd 'CastingRecastButton'
                $recast1 = Wait-AutoCastState $mainHwnd {
                    param($state)
                    $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
                    $narrator = @($state.roles | Where-Object { $_.roleId -eq $narratorId })[0]
                    ([string]$narrator.assignment -eq "$heldVoice (edge)") -and
                    (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
                    ($state.blockedText -eq '')
                }
                $recast1Vector = Get-AutoVectorKey $recast1
                $recast1Narrator = [string](@($recast1.roles | Where-Object { $_.roleId -eq $narratorId })[0].assignment)
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'recast-first'
                    narratorAssignment = $recast1Narrator
                    manualKept = ($recast1Narrator -eq "$heldVoice (edge)")
                    allAutomatic = ((@($recast1.roles | Where-Object { $_.roleId -in $characterIds -and $_.provenance -eq 'automatic' }).Count) -eq $characterIds.Count)
                    blockedText = [string]$recast1.blockedText
                    vector = $recast1Vector
                    roles = $recast1.roles
                })
                Invoke-ButtonById $mainHwnd 'CastingRecastButton'
                $recast2 = Wait-AutoCastState $mainHwnd {
                    param($state)
                    $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
                    $narrator = @($state.roles | Where-Object { $_.roleId -eq $narratorId })[0]
                    ([string]$narrator.assignment -eq "$heldVoice (edge)") -and
                    (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
                    ($state.blockedText -eq '')
                }
                $recast2Vector = Get-AutoVectorKey $recast2
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'recast-repeat'
                    vector = $recast2Vector
                    repeatIdentical = ($recast1Vector -eq $recast2Vector)
                    roles = $recast2.roles
                })
                Save-Shot ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'casting-automatic-recast'

                # No orphan worker may survive casting.
                Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; workerGone = (Wait-WorkerPythonGone 90) })

                # Close through the raw message and verify, with the analysis gate's truth
                # recorded: the UIA WindowPattern layer proved lossy on this ghost desktop
                # (earlier run evidence: Close() returned while the window stayed). A disabled
                # Analyze button at close time would mean the app drains a running analysis
                # and cancels the close; an enabled one means the window must close outright.
                $analyzeReadback = Find-ElementById $mainHwnd 'AnalyzeButton'
                $analyzeEnabledAtClose = ($null -ne $analyzeReadback) -and $analyzeReadback.Current.IsEnabled
                [void][StoneTextSmoke.DialogNative]::PostMessageW($mainHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
                $exitDeadline = [DateTime]::UtcNow.AddSeconds(15)
                $appExited = $false
                $windowClosed = $false
                while ([DateTime]::UtcNow -lt $exitDeadline) {
                    if (-not (Get-Process -Id $job.ProcessId -ErrorAction SilentlyContinue)) { $appExited = $true; break }
                    foreach ($element in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children,
                        [System.Windows.Automation.Condition]::TrueCondition)) {
                        $isTarget = ([int]$element.Current.ProcessId -eq [int]$job.ProcessId) -and ([string]$element.Current.Name -eq 'StoneText')
                        if ($isTarget) { $windowClosed = $false; break }
                        $windowClosed = $true
                    }
                    Start-Sleep -Milliseconds 400
                }
                $remaining = @()
                if (-not $appExited) {
                    foreach ($element in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children,
                        [System.Windows.Automation.Condition]::TrueCondition)) {
                        if ([int]$element.Current.ProcessId -eq [int]$job.ProcessId) {
                            $remaining += ('name=[{0}] class=[{1}] offscreen={2}' -f
                                $element.Current.Name, $element.Current.ClassName, $element.Current.IsOffscreen)
                        }
                    }
                }
                Add-EvidenceStep -Steps $steps -Step (@{
                    step = 'window-closed'
                    analyzeEnabledAtClose = $analyzeEnabledAtClose
                    windowClosedBeforeExit = $windowClosed
                    appExitedWithin15s = $appExited
                    remainingWindows = $remaining
                })
            }
        }
        Write-EvidenceDocument -Path $job.ResultFile -Steps $steps
    } catch {
        Write-EvidenceDocument -Path $job.ResultFile -Steps $steps -Ok $false -Error ([string]$_)
        exit 1
    }
    exit 0
}

# ---------------- Parent mode: orchestrates scenarios and the foreground proof. ----------------

New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null
if (-not (Test-Path (Join-Path $PublishDir 'StoneText.exe'))) { throw "Publish output not found: $PublishDir" }

# Prove the self-contained bundle starts from its bundled runtime only: point DOTNET_ROOT at a
# directory that does not exist and disable multilevel lookup; every launched child inherits this.
$env:DOTNET_ROOT = $runtimeIsolation['DOTNET_ROOT']
$env:DOTNET_ROOT_X86 = $runtimeIsolation['DOTNET_ROOT_X86']
$env:DOTNET_MULTILEVEL_LOOKUP = $runtimeIsolation['DOTNET_MULTILEVEL_LOOKUP']

# One file per folder: the picker view is virtualized, so the fixture must be the visible
# item where the dialog opens (the app's working directory).
$fixtureDir = Join-Path $SmokeRoot 'fixture-import'
New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
New-FixtureEpub (Join-Path $fixtureDir 'fixture.epub')

$foregroundBefore = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$script:smokePids = @()
$report = [ordered]@{
    started = (Get-Date).ToString('o')
    foregroundBefore = $foregroundBefore.ToInt64()
    scenarios = [ordered]@{}
}
$scenarios = if ($Scenario -eq 'All') {
    # ContainerProbe is opt-in: the AppContainer launch needs elevated ancestor traverse grants
    # on this repo layout (AGENTS.md, "AppContainer network-block"); it would fail every plain
    # run otherwise.
    @('ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction',
        'BookAnalysis', 'AnalysisAssets', 'AnalysisInterrupt')
} else { @($Scenario) }
$script:containerUsed = $false
$workerScript = $PSCommandPath

# PS 5.1's ConvertFrom-Json builds a case-insensitive PSCustomObject and rejects
# case-differing duplicate keys; the analysis result's raw pronoun counts keep
# their surface casing and legitimately hold both 'ME' and 'me'. The in-box
# JavaScriptSerializer is case-sensitive and throws on malformed JSON; exact
# duplicate keys take the last value, which the app's Dictionary-backed writer
# cannot emit.
function ConvertFrom-JsonCaseSensitive {
    param([Parameter(Mandatory = $true, ValueFromPipeline = $true)] [string]$Json)
    if (-not ('System.Web.Script.Serialization.JavaScriptSerializer' -as [type])) {
        Add-Type -AssemblyName System.Web.Extensions
    }
    $serializer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
    $serializer.MaxJsonLength = [int]::MaxValue
    return $serializer.DeserializeObject($Json)
}

# Review-edit evidence helpers: identity order is numeric-then-ordinal, matching the workflow's
# stable identity comparator; alias unions and row fingerprints compare as sets so evidence
# ordering cannot flip a gate.
function Get-SmallerIdentityId {
    param([string]$Left, [string]$Right)
    $leftNumber = [long]0
    $rightNumber = [long]0
    $leftIsNumeric = [long]::TryParse($Left, [ref]$leftNumber)
    $rightIsNumeric = [long]::TryParse($Right, [ref]$rightNumber)
    if ($leftIsNumeric -and -not $rightIsNumeric) { return $Left }
    if ($rightIsNumeric -and -not $leftIsNumeric) { return $Right }
    if ($leftIsNumeric -and $rightIsNumeric -and $leftNumber -ne $rightNumber) {
        if ($leftNumber -lt $rightNumber) { return $Left } else { return $Right }
    }
    if ([string]::CompareOrdinal($Left, $Right) -le 0) { return $Left } else { return $Right }
}

function Get-AliasKey {
    param([object]$Row)
    $aliases = @()
    if ($null -ne $Row -and $null -ne $Row.parsed -and $null -ne $Row.parsed.aliases) { $aliases = @($Row.parsed.aliases) }
    return (@($aliases | Sort-Object) -join ';')
}

function Get-RowContentKey {
    # Row identity without the rank: a merge removes a member row, so the surviving rows'
    # ranks renumber densely while their content must not move.
    param([object]$Row)
    if ($null -eq $Row -or $null -eq $Row.parsed) { return '<unparsed>' }
    return ("{0}|{1}|{2}" -f $Row.parsed.name, $Row.parsed.count, (Get-AliasKey $Row))
}

function Get-RowFingerprint {
    param([object]$Row)
    if ($null -eq $Row -or $null -eq $Row.parsed) { return '<unparsed>' }
    return ("{0}|{1}" -f $Row.parsed.rank, (Get-RowContentKey $Row))
}

function Invoke-WorkerOnDesktop {
    param([hashtable]$WorkerArgs, [string]$DesktopName)
    $resultFile = Join-Path $evidenceDir ("worker-{0}-{1}.json" -f $WorkerArgs.Scenario, [Guid]::NewGuid().ToString('N'))
    $WorkerArgs.ResultFile = $resultFile
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(($WorkerArgs | ConvertTo-Json -Depth 4 -Compress)))
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$workerScript`" -Worker -WorkerJson $encoded"
    $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
        $DesktopName, $powershell, $arguments, $SmokeRoot,
        (Join-Path $evidenceDir 'worker.stdout.log'),
        (Join-Path $evidenceDir 'worker.stderr.log'))
    $workerApp = @{ Handle = $handles[0]; Pid = [int]$handles[1] }
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(([int]$WorkerArgs.TimeoutSeconds + 30))
        while ([DateTime]::UtcNow -lt $deadline -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($workerApp.Handle)) {
            Start-Sleep -Milliseconds 500
        }
    } finally {
        [StoneTextSmoke.Launcher]::Kill($workerApp.Handle)
        [StoneTextSmoke.Launcher]::Close($workerApp.Handle)
    }
    if (-not (Test-Path $resultFile)) { throw "UIA worker produced no result file. stderr: $(Read-Log (Join-Path $evidenceDir 'worker.stderr.log'))" }
    return (Get-Content $resultFile -Raw | ConvertFrom-Json)
}

foreach ($scenario in $scenarios) {
    $desktopName = "StoneTextSmoke_$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
    $desktopHandle = [StoneTextSmoke.Launcher]::CreateDesktop($desktopName)
    try {
        switch ($scenario) {
            'ConfigFailure' {
                $dataRoot = Join-Path $SmokeRoot 'data-config-failure'
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                # The shipped example shape: data_root unset. The invalid config is in place
                # before CreateProcess, so the app cannot start with a valid one.
                $app = Start-StoneText -DesktopName $desktopName -AppDir $PublishDir -DataRoot '' -WorkingDirectory $SmokeRoot -Tag 'config-failure'
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'ConfigFailure'; ProcessId = $app.Pid; TimeoutSeconds = 60
                    } -DesktopName $desktopName
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 20
                    $report.scenarios.ConfigFailure = [ordered]@{
                        worker = $job
                        exitCode = $exitCode
                        stderr = (Read-Log (Join-Path $evidenceDir 'config-failure.stderr.log'))
                        noWorkTreeCreated = -not (Test-Path (Join-Path $dataRoot 'work'))
                    }
                } finally {
                    Stop-App $app
                }
            }
            'SecondCopy' {
                $dataA = Join-Path $SmokeRoot 'data-second-copy-a'
                $dataB = Join-Path $SmokeRoot 'data-second-copy-b'
                New-Item -ItemType Directory -Force -Path $dataA, $dataB | Out-Null
                $app2Dir = Join-Path $SmokeRoot 'app2'
                if (-not (Test-Path $app2Dir)) {
                    New-Item -ItemType Junction -Path $app2Dir -Target $PublishDir | Out-Null
                }
                $first = Start-StoneText -DesktopName $desktopName -AppDir $PublishDir -DataRoot $dataA -Tag 'second-copy-first'
                try {
                    $deadline = [DateTime]::UtcNow.AddSeconds(30)
                    while (-not (Test-LockHeld $dataA) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
                    $lockHeldByFirst = Test-LockHeld $dataA
                    $second = Start-StoneText -DesktopName $desktopName -AppDir $app2Dir -DataRoot $dataB -Tag 'second-copy-second'
                    try {
                        $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                            Scenario = 'SecondCopy'; ProcessId = $second.Pid; TimeoutSeconds = 60
                        } -DesktopName $desktopName
                        $exitCode = Wait-Exit -App $second -TimeoutSeconds 20
                        $firstStillRunning = $null -eq [StoneTextSmoke.Launcher]::ExitCode($first.Handle)
                        $report.scenarios.SecondCopy = [ordered]@{
                            lockHeldByFirst = $lockHeldByFirst
                            secondWorker = $job
                            secondExitCode = $exitCode
                            firstStillRunning = $firstStillRunning
                        }
                    } finally {
                        Stop-App $second
                    }
                } finally {
                    Stop-App $first
                }
            }
            'CrashRelease' {
                $dataRoot = Join-Path $SmokeRoot 'data-crash'
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                $first = Start-StoneText -DesktopName $desktopName -AppDir $PublishDir -DataRoot $dataRoot -Tag 'crash-first'
                $firstClosed = $false
                try {
                    $deadline = [DateTime]::UtcNow.AddSeconds(30)
                    while (-not (Test-LockHeld $dataRoot) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
                    $lockHeld = Test-LockHeld $dataRoot
                    [System.Diagnostics.Process]::GetProcessById([int]$first.Pid).Kill()
                    $crashWait = [DateTime]::UtcNow.AddSeconds(15)
                    while ([DateTime]::UtcNow -lt $crashWait -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($first.Handle)) { Start-Sleep -Milliseconds 250 }
                    $crashExitCode = [StoneTextSmoke.Launcher]::ExitCode($first.Handle)
                    # Handle teardown is asynchronous; give the OS a moment to release file locks.
                    $lockFreeAfterCrash = $false
                    $freeWait = [DateTime]::UtcNow.AddSeconds(5)
                    while ([DateTime]::UtcNow -lt $freeWait) {
                        if (-not (Test-LockHeld $dataRoot)) { $lockFreeAfterCrash = $true; break }
                        Start-Sleep -Milliseconds 250
                    }
                    [StoneTextSmoke.Launcher]::Close($first.Handle)
                    $firstClosed = $true

                    $relaunched = Start-StoneText -DesktopName $desktopName -AppDir $PublishDir -DataRoot $dataRoot -Tag 'crash-relaunch'
                    try {
                        Start-Sleep -Seconds 5
                        $relaunchRunning = $null -eq [StoneTextSmoke.Launcher]::ExitCode($relaunched.Handle)
                        $lockHeldAfterRelaunch = Test-LockHeld $dataRoot
                    } finally {
                        Stop-App $relaunched
                    }
                    $report.scenarios.CrashRelease = [ordered]@{
                        lockHeldBeforeCrash = $lockHeld
                        crashExitCode = $crashExitCode
                        lockFreeAfterCrash = $lockFreeAfterCrash
                        relaunchRunning = $relaunchRunning
                        lockHeldAfterRelaunch = $lockHeldAfterRelaunch
                    }
                } finally {
                    if (-not $firstClosed) { Stop-App $first }
                }
            }
            'ImportInteraction' {
                # The import window runs on the caller's default desktop: WPF's render pipeline
                # and the OS file picker need an interactive desktop. The smoke never owns the
                # user's foreground window; the final focus check fails the run if it ever did.
                $dataRoot = Join-Path $SmokeRoot 'data-import'
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                # Working directory = the fixture folder: the app's picker starts in the launch
                # directory, so the dialog opens straight at fixture.epub.
                $app = Start-StoneText -DesktopName '' -AppDir $PublishDir -DataRoot $dataRoot -Tag 'import-run' `
                    -WorkingDirectory $fixtureDir
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'ImportInteraction'; ProcessId = $app.Pid; TimeoutSeconds = 90
                        ToggleRows = @(1, 9)
                    } -DesktopName ''
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 30
                    $workTrees = @(Get-ChildItem (Join-Path $dataRoot 'work') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                        [ordered]@{ id = $_.Name; areas = @(Get-ChildItem $_.FullName -Directory | ForEach-Object Name) }
                    })
                    $report.scenarios.ImportInteraction = [ordered]@{
                        worker = $job
                        exitCode = $exitCode
                        ownedWorkTrees = $workTrees
                    }
                } finally {
                    Stop-App $app
                }
            }
            'ContainerProbe' {
                $script:containerUsed = $true
                $probeAppDir = Join-Path $SmokeRoot 'container-probe-app'
                New-Item -ItemType Directory -Force -Path $probeAppDir | Out-Null
                # The runner quotes each argument; paths with spaces stay single arguments.
                Invoke-BuildRobocopy -Name 'probe runtime staging' -ArgumentList @(
                    (Join-Path $PublishDir 'runtime\booknlp'),
                    (Join-Path $probeAppDir 'runtime\booknlp'),
                    '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                $sid = [StoneTextSmoke.Container]::SidString($script:containerName)
                Grant-ContainerAccess $sid @($probeAppDir, $smokeTemp)
                try {
                    $inProbe = Invoke-SocketProbe -AppDir $probeAppDir -Mode 'in'
                    $outProbe = Invoke-SocketProbe -AppDir $probeAppDir -Mode 'out'
                } catch {
                    if ($_.Exception.Message -match 'CreateProcessW failed.*error 2') {
                        throw ("AppContainer launch denied: the container SID lacks traverse on a repo ancestor " +
                            "directory (CreateProcessW reports it as file-not-found). Grant 'RX' for the derived " +
                            "SID on every ancestor from the drive root down to .work/scratch/smoke in an ELEVATED console, " +
                            "then rerun. Full diagnosis: AGENTS.md, 'AppContainer network-block'.")
                    }
                    throw
                }
                $report.scenarios.ContainerProbe = [ordered]@{
                    container = $script:containerName
                    sid = $sid
                    inContainer = $inProbe
                    outside = $outProbe
                    deniedInside = (@($inProbe.probes | Where-Object { -not $_.connected }).Count -eq @($inProbe.probes).Count)
                    controlOutsideConnected = (@($outProbe.probes | Where-Object { $_.connected }).Count -ge 1)
                }
            }
            'BookAnalysis' {
                # Relocated application path with spaces and non-ASCII, as a real copy.
                $appDir = Join-Path $SmokeRoot 'analysis-app\St one Tëxt Böök Äpp'
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
                Invoke-BuildRobocopy -Name 'relocated app staging' -ArgumentList @(
                    $PublishDir, $appDir,
                    '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
                    throw "publish output has no staged worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
                }

                $dataRoot = Join-Path $SmokeRoot 'analysis-data'
                if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                $bookInfo = New-WholeBookEpub -BookDir (Join-Path $SmokeRoot 'books') -LaunchDir (Join-Path $SmokeRoot 'book-launch')

                # The kernel-enforced network block is the opt-in ContainerProbe scenario: an
                # AppContainer launch needs traverse grants for the container SID along the
                # repo's whole ancestor chain, which needs an elevated console on this layout
                # (AGENTS.md, "AppContainer network-block"). This scenario exercises the
                # production offline path and records the unexercised block honestly.
                $app = Start-StoneText -DesktopName '' -AppDir $appDir -DataRoot $dataRoot -Tag 'analysis-run' `
                    -WorkingDirectory (Join-Path $SmokeRoot 'book-launch')
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'BookAnalysis'; ProcessId = $app.Pid; TimeoutSeconds = 1800
                        ToggleRows = @(1); ExpectedRows = 2; BookStem = 'alice-tome1'; AppDir = $appDir
                        DataRoot = $dataRoot
                    } -DesktopName ''
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 60

                    $workTree = @(Get-ChildItem (Join-Path $dataRoot 'work') -Directory)[0]
                    $analysisArea = Join-Path $workTree.FullName 'analysis'
                    $inputJson = Get-Content (Join-Path $analysisArea 'input.json') -Raw -Encoding UTF8 | ConvertFrom-Json
                    # Keys inside characters.pronouns keep raw pronoun casing ('ME' and 'me'),
                    # so the result parses through the case-sensitive reader; only the fields
                    # the gates consume are read from it.
                    $resultJson = Get-Content (Join-Path $analysisArea 'result.json') -Raw -Encoding UTF8 | ConvertFrom-JsonCaseSensitive
                    $excludedInInput = @($inputJson.chapters | Where-Object { $_.spine_index -eq 1 })
                    $spansHitExcluded = @($resultJson['characters'] | ForEach-Object { $_['spans'] } | Where-Object { $_['spine_index'] -eq 1 })
                    $bookTxt = Get-Content (Join-Path $analysisArea 'output/book.txt') -Raw -Encoding UTF8
                    $bookTxtLacksExcluded = -not $bookTxt.Contains($bookInfo.excludedChapterProbe)

                    $exitStep = Get-EvidenceStep -Steps $job.steps -Name 'worker-exited-before-review'
                    $rowStep = Get-EvidenceStep -Steps $job.steps -Name 'review-rows'
                    $diskStep = Get-EvidenceStep -Steps $job.steps -Name 'work-disk'
                    $sampleStep = Get-EvidenceStep -Steps $job.steps -Name 'review-samples'
                    $limitationStep = Get-EvidenceStep -Steps $job.steps -Name 'attribution-limitation'
                    $gateStep = Get-EvidenceStep -Steps $job.steps -Name 'analyze-gated-after-success'
                    $beforeEditStep = Get-EvidenceStep -Steps $job.steps -Name 'review-before'
                    $afterRenameStep = Get-EvidenceStep -Steps $job.steps -Name 'review-after-rename'
                    $beforeMergeStep = Get-EvidenceStep -Steps $job.steps -Name 'review-before-merge'
                    $afterMergeStep = Get-EvidenceStep -Steps $job.steps -Name 'review-after-merge'
                    $gatesNoSelection = Get-EvidenceStep -Steps $job.steps -Name 'edit-gates-no-selection'
                    $gatesOneSelected = Get-EvidenceStep -Steps $job.steps -Name 'edit-gates-one-selected'
                    $gatesTwoSelected = Get-EvidenceStep -Steps $job.steps -Name 'edit-gates-two-selected'
                    $gatesAfterMerge = Get-EvidenceStep -Steps $job.steps -Name 'edit-gates-after-merge'
                    $noRerunStep = Get-EvidenceStep -Steps $job.steps -Name 'no-rerun-after-edits'

                    # Gate the review edits on consumer behavior, computed from the recorded row
                    # state rather than substrings: rename moved only the renamed row's display
                    # name; the merge kept the count sum and the alias union on the smallest-id
                    # survivor; the gates follow selection; the worker never ran again.
                    $beforeRows = @($beforeEditStep.rows)
                    $renamedId = [string]$afterRenameStep.renamedId
                    $newName = [string]$afterRenameStep.newName
                    $renamedBefore = @($beforeRows | Where-Object { $_.characterId -eq $renamedId })[0]
                    $renamedAfter = @(@($afterRenameStep.rows) | Where-Object { $_.characterId -eq $renamedId })[0]
                    $renameOtherUnchanged = (@($beforeRows | Where-Object { $_.characterId -ne $renamedId }).Count -eq (@(@($afterRenameStep.rows) | Where-Object { $_.characterId -ne $renamedId }).Count))
                    if ($renameOtherUnchanged) {
                        foreach ($otherBefore in @($beforeRows | Where-Object { $_.characterId -ne $renamedId })) {
                            $otherAfter = @(@($afterRenameStep.rows) | Where-Object { $_.characterId -eq [string]$otherBefore.characterId })[0]
                            if ((Get-RowFingerprint $otherBefore) -ne (Get-RowFingerprint $otherAfter)) { $renameOtherUnchanged = $false; break }
                        }
                    }

                    $mergedRowIds = @()
                    foreach ($raw in @($afterMergeStep.mergedIds)) { $mergedRowIds += [string]$raw }
                    $survivorId = if ($mergedRowIds.Count -gt 0) { $mergedRowIds[0] } else { '' }
                    foreach ($candidate in $mergedRowIds) { $survivorId = Get-SmallerIdentityId $survivorId $candidate }
                    $beforeMergeRows = @($beforeMergeStep.rows)
                    $afterMergeRows = @($afterMergeStep.rows)
                    $memberRows = @($beforeMergeRows | Where-Object { $mergedRowIds -contains [string]$_.characterId })
                    $survivorRow = @($afterMergeRows | Where-Object { [string]$_.characterId -eq $survivorId })[0]
                    $memberCountSum = 0
                    foreach ($member in $memberRows) { $memberCountSum += [int]$member.parsed.count }
                    $survivorCount = if ($null -ne $survivorRow -and $null -ne $survivorRow.parsed) { [int]$survivorRow.parsed.count } else { -1 }
                    $unionAliases = @()
                    foreach ($member in $memberRows) {
                        if ($null -ne $member.parsed -and $null -ne $member.parsed.aliases) { $unionAliases += @($member.parsed.aliases) }
                    }
                    $unionKey = (@($unionAliases | Select-Object -Unique | Sort-Object) -join ';')
                    $survivorBefore = @($memberRows | Where-Object { [string]$_.characterId -eq $survivorId })[0]
                    $survivorRankBefore = if ($null -ne $survivorBefore -and $null -ne $survivorBefore.parsed) { [int]$survivorBefore.parsed.rank } else { -1 }
                    $survivorRankAfter = if ($null -ne $survivorRow -and $null -ne $survivorRow.parsed) { [int]$survivorRow.parsed.rank } else { -1 }
                    $mergeOtherUnchanged = (@($beforeMergeRows | Where-Object { ($mergedRowIds -notcontains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) }).Count -eq @($afterMergeRows | Where-Object { ($mergedRowIds -notcontains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) }).Count)
                    if ($mergeOtherUnchanged) {
                        foreach ($otherBefore in @($beforeMergeRows | Where-Object { ($mergedRowIds -notcontains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) })) {
                            $otherAfter = @($afterMergeRows | Where-Object { [string]$_.characterId -eq [string]$otherBefore.characterId })[0]
                            if ((Get-RowContentKey $otherBefore) -ne (Get-RowContentKey $otherAfter)) { $mergeOtherUnchanged = $false; break }
                        }
                    }
                    # The merge renumbers the surviving rows: document order is rank order and
                    # the ranks stay a dense 1..N, so no row can hide outside the ranking.
                    if ($mergeOtherUnchanged) {
                        $expectedRank = 1
                        foreach ($mergedRow in $afterMergeRows) {
                            if (-not $mergedRow.parsed -or ([int]$mergedRow.parsed.rank -ne $expectedRank)) { $mergeOtherUnchanged = $false; break }
                            $expectedRank++
                        }
                    }

                    $reviewEdits = [ordered]@{
                        rename = [ordered]@{
                            renamedId = $renamedId
                            newName = $newName
                            applied = ($null -ne $renamedAfter -and $null -ne $renamedAfter.parsed -and ([string]$renamedAfter.parsed.name -eq $newName))
                            countUnchanged = ($null -ne $renamedBefore -and $null -ne $renamedAfter -and ([int]$renamedBefore.parsed.count -eq [int]$renamedAfter.parsed.count))
                            aliasesUnchanged = ((Get-AliasKey $renamedBefore) -eq (Get-AliasKey $renamedAfter))
                            rankUnchanged = ($null -ne $renamedBefore -and $null -ne $renamedAfter -and ([int]$renamedBefore.parsed.rank -eq [int]$renamedAfter.parsed.rank))
                            otherRowsUnchanged = $renameOtherUnchanged
                        }
                        merge = [ordered]@{
                            mergedRowIds = $mergedRowIds
                            survivorId = $survivorId
                            rowCountBefore = $beforeMergeRows.Count
                            rowCountAfter = $afterMergeRows.Count
                            rowCountReduced = ($beforeMergeRows.Count - $afterMergeRows.Count -eq ($mergedRowIds.Count - 1))
                            mergedRowsGone = (@($afterMergeRows | Where-Object { ($mergedRowIds -contains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) }).Count -eq 0)
                            countSumPreserved = ($survivorCount -eq $memberCountSum)
                            aliasUnionMatched = ((Get-AliasKey $survivorRow) -eq $unionKey)
                            survivorIsSmallestId = ($null -ne $survivorRow)
                            rankBefore = $survivorRankBefore
                            rankAfter = $survivorRankAfter
                            rankNotWorse = ($survivorRankAfter -le $survivorRankBefore -and $survivorRankBefore -ge 1)
                            otherRowsUnchanged = $mergeOtherUnchanged
                        }
                        gates = [ordered]@{
                            noSelectionEditsDisabled = ((-not [bool]$gatesNoSelection.renameEnabled) -and (-not [bool]$gatesNoSelection.mergeEnabled))
                            oneSelectedRenameOnly = (([bool]$gatesOneSelected.renameEnabled) -and (-not [bool]$gatesOneSelected.mergeEnabled) -and (@($gatesOneSelected.selectedIds).Count -eq 1))
                            twoSelectedMergeOnly = ((-not [bool]$gatesTwoSelected.renameEnabled) -and ([bool]$gatesTwoSelected.mergeEnabled) -and (@($gatesTwoSelected.selectedIds).Count -eq 2))
                            clearedAfterMerge = ((-not [bool]$gatesAfterMerge.renameEnabled) -and (-not [bool]$gatesAfterMerge.mergeEnabled))
                        }
                        noRerunAfterEdits = [bool]$noRerunStep.workerGone
                    }

                    $versions = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
                        -Script $versionsProbeSource -ScriptName 'versions' `
                        -Environment @{ HF_HUB_OFFLINE = '1'; TRANSFORMERS_OFFLINE = '1' }
                    $policy = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
                        -Script $policyProbeSource -ScriptName 'policy'

                    $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
                    $report.scenarios.BookAnalysis = [ordered]@{
                        book = $bookInfo
                        appPath = $appDir
                        cwd = (Join-Path $SmokeRoot 'book-launch')
                        network = [ordered]@{
                            exercised = $false
                            mechanism = 'kernel-enforced AppContainer block NOT exercised this run: opt-in via ContainerProbe (elevated console needed for ancestor traverse grants; see AGENTS.md)'
                            offlineEnv = 'worker sets HF_HUB_OFFLINE=1, TRANSFORMERS_OFFLINE=1, HF_DATASETS_OFFLINE=1 before any transformers import (env-only, not a kernel block)'
                        }
                        worker = $job
                        exitCode = $exitCode
                        reviewRows = $rowStep.rows
                        workerExitedBeforeReview = [bool]$exitStep.workerGone
                        analyzeGatedAfterSuccess = [bool]$gateStep.gated
                        reviewEdits = $reviewEdits
                        excludedChapter = [ordered]@{
                            absentFromInput = ($excludedInInput.Count -eq 0)
                            absentFromSpans = ($spansHitExcluded.Count -eq 0)
                            absentFromModelInput = $bookTxtLacksExcluded
                            probe = $bookInfo.excludedChapterProbe
                        }
                        measurements = $resultJson['measurements']
                        # Actual sampled peak over the run plus the end size, recorded separately.
                        peakAnalysisWorkDiskBytes = $diskStep.peakBytes
                        endAnalysisWorkDiskBytes = $diskStep.endBytes
                        workDiskSamples = $diskStep.samples
                        reviewSampleCount = $sampleStep.count
                        reviewSamples = $sampleStep.samples
                        attributionLimitation = $limitationStep
                        noOrphanWorkers = ($orphanPids.Count -eq 0)
                        versions = $versions
                        torchPolicy = $policy
                    }
                } finally {
                    Stop-App $app
                }
            }
            'AnalysisAssets' {
                $variants = @(
                    @{ tag = 'missing'; dir = 'App Missing Models'; corrupt = $false },
                    @{ tag = 'corrupt'; dir = 'App Corrupt Model'; corrupt = $true })
                $results = [ordered]@{}
                foreach ($variant in $variants) {
                    $appDir = Join-Path (Join-Path $SmokeRoot 'asset-apps') $variant.dir
                    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
                    Invoke-BuildRobocopy -Name "asset-app staging $($variant.tag)" -ArgumentList @(
                        $PublishDir, $appDir,
                        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                    $checkpoint = Join-Path $appDir 'models/booknlp/big/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'
                    if ($variant.corrupt) {
                        # Corrupt content in place: same file, garbage payload, non-zero size.
                        $stream = [System.IO.File]::Open($checkpoint, 'Open', 'Write')
                        try {
                            $stream.Write([byte[]](0xDE, 0xAD, 0xBE, 0xEF, 0xDE, 0xAD, 0xBE, 0xEF), 0, 8)
                        } finally {
                            $stream.Dispose()
                        }
                    } else {
                        Remove-Item $checkpoint -Force
                    }
                    $dataRoot = Join-Path $SmokeRoot ("analysis-data-assets-" + $variant.tag)
                    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

                    $app = Start-StoneText -DesktopName '' -AppDir $appDir -DataRoot $dataRoot -Tag "asset-$($variant.tag)" `
                        -WorkingDirectory (Join-Path $SmokeRoot 'fixture-import')
                    try {
                        $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                            Scenario = 'AnalysisAssets'; ProcessId = $app.Pid; TimeoutSeconds = 600
                            EvidenceTag = "asset-$($variant.tag)"; AppDir = $appDir
                            AssetsMode = $variant.tag
                        } -DesktopName ''
                        $exitCode = Wait-Exit -App $app -TimeoutSeconds 30
                        $dialogStep = Get-EvidenceStep -Steps $job.steps -Name 'failure-dialog'
                        $gateStep = Get-EvidenceStep -Steps $job.steps -Name 'analyze-gated-after-failure'
                        $results[$variant.tag] = [ordered]@{
                            worker = $job
                            exitCode = $exitCode
                            failureText = $dialogStep.text
                            analyzeGated = [bool]$gateStep.gated
                        }
                    } finally {
                        Stop-App $app
                    }
                }
                $report.scenarios.AnalysisAssets = $results
                # The variant copies are proof scaffolding; the evidence is in $results and the
                # screenshots. Free the disk immediately.
                Remove-Item (Join-Path $SmokeRoot 'asset-apps') -Recurse -Force -ErrorAction SilentlyContinue
            }
            'AnalysisInterrupt' {
                $appDir = Join-Path $SmokeRoot 'analysis-app\St one Tëxt Böök Äpp'
                if (-not (Test-Path (Join-Path $appDir 'StoneText.exe'))) {
                    throw 'AnalysisInterrupt needs the relocated app from the BookAnalysis scenario (or run BookAnalysis first).'
                }
                $results = [ordered]@{}
                foreach ($phase in @('cancel', 'kill', 'shutdown')) {
                    $dataRoot = Join-Path $SmokeRoot ("analysis-data-interrupt-" + $phase)
                    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

                    $app = Start-StoneText -DesktopName '' -AppDir $appDir -DataRoot $dataRoot -Tag "interrupt-$phase" `
                        -WorkingDirectory $fixtureDir
                    try {
                        $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                            Scenario = 'AnalysisInterrupt'; ProcessId = $app.Pid; TimeoutSeconds = 900
                            Phase = $phase; AppDir = $appDir
                        } -DesktopName ''
                        $workerObserved = Get-EvidenceStep -Steps $job.steps -Name 'worker-python-running'

                        $beforePids = @($workerObserved.workers | ForEach-Object { [int]($_ -replace ':.*', '') })
                        # A phase only proves reaping when a live worker was seen first; an empty
                        # pid list would make every orphan/late-output check below pass trivially.
                        $workerSeen = ($null -ne $workerObserved -and $beforePids.Count -gt 0)
                        if ($phase -eq 'kill') {
                            # Hard kill with a live model run: kill-on-close must reap the worker
                            # and no late result may ever appear. The kill must hit a live app: an
                            # app that died on its own lets job-close reap the worker trivially,
                            # which is an app defect, so it is recorded and fails the gate. Kill
                            # goes through the retained process handle; re-resolving the pid here
                            # races the exit and throws before the report is written.
                            $alreadyExitedBeforeKill = ($null -ne [StoneTextSmoke.Launcher]::ExitCode($app.Handle))
                            $killIssued = -not $alreadyExitedBeforeKill
                            if ($killIssued) { [StoneTextSmoke.Launcher]::Kill($app.Handle) }
                            $exitDeadline = [DateTime]::UtcNow.AddSeconds(20)
                            while ([DateTime]::UtcNow -lt $exitDeadline -and $null -eq [StoneTextSmoke.Launcher]::ExitCode($app.Handle)) { Start-Sleep -Milliseconds 250 }
                            $appExitConfirmed = ($null -ne [StoneTextSmoke.Launcher]::ExitCode($app.Handle))
                            $reapDeadline = [DateTime]::UtcNow.AddSeconds(15)
                            while ([DateTime]::UtcNow -lt $reapDeadline -and @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }).Count -gt 0) { Start-Sleep -Milliseconds 250 }
                            $lateOutput = $false
                            $lateDeadline = [DateTime]::UtcNow.AddSeconds(10)
                            while ([DateTime]::UtcNow -lt $lateDeadline) {
                                if (@(Get-ChildItem (Join-Path $dataRoot 'work') -Recurse -Filter 'result.json' -ErrorAction SilentlyContinue).Count -gt 0) { $lateOutput = $true; break }
                                Start-Sleep -Milliseconds 500
                            }
                            $orphans = @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                            $results[$phase] = [ordered]@{
                                worker = $job
                                appPid = $app.Pid
                                workerPids = $beforePids
                                workerSeen = $workerSeen
                                alreadyExitedBeforeKill = $alreadyExitedBeforeKill
                                killIssued = $killIssued
                                appExitConfirmed = $appExitConfirmed
                                workerExited = ($orphans.Count -eq 0)
                                noLateResult = -not $lateOutput
                            }
                        } else {
                            $timeoutSeconds = if ($phase -eq 'shutdown') { 150 } else { 30 }
                            $exitCode = Wait-Exit -App $app -TimeoutSeconds $timeoutSeconds
                            $orphans = @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                            $committed = @(Get-ChildItem (Join-Path $dataRoot 'work') -Recurse -Filter 'result.json' -ErrorAction SilentlyContinue)
                            # Cancel is one of the attempt-consuming outcomes: with a live worker
                            # cancelled, Analyze must read gated until a fresh import. Shutdown
                            # drains the analysis without recording a settled step.
                            $analyzeGated = $false
                            if ($phase -eq 'cancel') {
                                $analyzeGated = [bool](Get-EvidenceStep -Steps $job.steps -Name 'settled').analyzeGated
                            }
                            $results[$phase] = [ordered]@{
                                worker = $job
                                appPid = $app.Pid
                                workerPids = $beforePids
                                workerSeen = $workerSeen
                                exitCode = $exitCode
                                workerExited = ($orphans.Count -eq 0)
                                noCommittedResult = ($committed.Count -eq 0)
                                analyzeGated = $analyzeGated
                            }
                        }
                    } finally {
                        Stop-App $app
                    }
                }
                $report.scenarios.AnalysisInterrupt = $results
            }
            'EdgePreview' {
                # Opt-in live-service scenario: real Edge catalog fetch and real previews of
                # the fixed preview sentence through the staged runtime/edge worker bundle, real
                # synthesis cancellation, the close-before-delete file release, PCM WAV playback
                # through the production player class, and the committed 24 kHz/96 kbps mono MP3
                # probed by frame-walk arithmetic. Needs internet and an audio output device;
                # unreachable service or missing device is a reported prerequisite failure.
                $appDir = Join-Path $SmokeRoot 'edge-preview-app'
                New-Item -ItemType Directory -Force -Path $appDir | Out-Null
                Invoke-BuildRobocopy -Name 'edge preview app staging' -ArgumentList @(
                    $PublishDir, $appDir,
                    '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                if (-not (Test-Path (Join-Path $appDir 'runtime/edge/python.exe'))) {
                    throw "publish output has no staged edge worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
                }
                $dataRoot = Join-Path $SmokeRoot 'edge-preview-data'
                if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                # Any EPUB works: the casting phases need only a live import, no analysis. The
                # cached whole-book tome keeps the run offline-fast and the picker staging honest.
                $bookInfo = New-WholeBookEpub -BookDir (Join-Path $SmokeRoot 'books') -LaunchDir (Join-Path $SmokeRoot 'book-launch')

                $app = Start-StoneText -DesktopName '' -AppDir $appDir -DataRoot $dataRoot -Tag 'edge-preview' `
                    -WorkingDirectory (Join-Path $SmokeRoot 'book-launch')
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'EdgePreview'; ProcessId = $app.Pid; TimeoutSeconds = 600
                        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
                    } -DesktopName ''
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 60

                    $catalogStep = Get-EvidenceStep -Steps $job.steps -Name 'live-catalog'
                    $deviceStep = Get-EvidenceStep -Steps $job.steps -Name 'media-device'
                    $cancelStep = Get-EvidenceStep -Steps $job.steps -Name 'cancel-preview'
                    $releaseStep = Get-EvidenceStep -Steps $job.steps -Name 'release-previous-preview'
                    $mp3PlaybackStep = Get-EvidenceStep -Steps $job.steps -Name 'preview-b-playback'
                    $wavStep = Get-EvidenceStep -Steps $job.steps -Name 'wav-playback'
                    $formatStep = Get-EvidenceStep -Steps $job.steps -Name 'format-probe'
                    $orphansStep = Get-EvidenceStep -Steps $job.steps -Name 'workers-gone'

                    $wavAudibleSituation = if (-not [bool]$deviceStep.renderDevicePresent) {
                        'no active render device present: playback proven by MediaOpened and duration only, no audible claim possible'
                    } else {
                        'render device present; audibility rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero)'
                    }

                    $report.scenarios.EdgePreview = [ordered]@{
                        appPath = $appDir
                        book = $bookInfo
                        worker = $job
                        exitCode = $exitCode
                        catalog = [ordered]@{
                            uiRowCount = [int]$catalogStep.uiRowCount
                            uiVoiceIds = $catalogStep.uiVoiceIds
                            workerVoiceCount = [int]$catalogStep.workerVoiceCount
                            workerAvailableCount = [int]$catalogStep.workerAvailableCount
                            sourceRevision = [string]$catalogStep.sourceRevision
                            countsMatch = ([int]$catalogStep.uiRowCount -eq [int]$catalogStep.workerVoiceCount)
                            staleNotice = [string]$catalogStep.staleNotice
                            previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
                        }
                        prerequisite = [ordered]@{
                            liveServiceReachable = ([int]$catalogStep.workerVoiceCount -gt 0 -and [int]$catalogStep.uiRowCount -gt 0)
                            mediaDevicePresent = [bool]$deviceStep.renderDevicePresent
                            policy = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
                        }
                        cancel = [ordered]@{
                            voiceId = [string]$cancelStep.voiceId
                            aWorkerPids = $cancelStep.aWorkerPids
                            aWorkerSeen = [bool]$cancelStep.aWorkerSeen
                            aWorkerExited = [bool]$cancelStep.aWorkerExited
                            aCommittedBeforeCancelClick = [bool]$cancelStep.aCommittedBeforeCancelClick
                            aPartOrOutputLeft = [bool]$cancelStep.aPartOrOutputLeft
                            noLateACommit = (-not [bool]$cancelStep.aPartOrOutputLeft)
                            bVoiceId = [string]$cancelStep.bVoiceId
                            bCommitted = [bool]$cancelStep.bCommitted
                            filesWhenCancelQueued = $cancelStep.filesWhenCancelQueued
                            filesAfterBCancelSettled = $cancelStep.filesAfterBCancelSettled
                        }
                        release = [ordered]@{
                            previousVoiceId = [string]$releaseStep.previousVoiceId
                            previousFilePresent = [bool]$releaseStep.previousFilePresent
                            previousFileDeleted = [bool]$releaseStep.previousFileDeleted
                            newVoiceId = [string]$releaseStep.newVoiceId
                            newFileCommitted = [bool]$releaseStep.newFileCommitted
                            filesAfter = $releaseStep.filesAfter
                        }
                        playback = [ordered]@{
                            mp3 = [ordered]@{
                                voiceId = [string]$mp3PlaybackStep.voiceId
                                file = [string]$mp3PlaybackStep.file
                                bytes = [long]$mp3PlaybackStep.bytes
                            }
                            wav = [ordered]@{
                                mediaOpened = [bool]$wavStep.mediaOpened
                                durationSeconds = [double]$wavStep.durationSeconds
                                positionAdvanced = [bool]$wavStep.positionAdvanced
                                maxPositionSeconds = [double]$wavStep.maxPositionSeconds
                                mediaFailed = [string]$wavStep.mediaFailed
                                copyReleasedAfterClose = [bool]$wavStep.copyReleasedAfterClose
                                playerHost = [string]$wavStep.playerHost
                                audibleDeviceSituation = $wavAudibleSituation
                            }
                        }
                        format = [ordered]@{
                            method = [string]$formatStep.method
                            ffprobeStaged = [bool]$formatStep.ffprobeStaged
                            file = [string]$formatStep.file
                            bytes = [long]$formatStep.bytes
                            frames = [int]$formatStep.frames
                            durationSeconds = [double]$formatStep.durationSeconds
                            arithmeticBitrateBps = [int]$formatStep.arithmeticBitrateBps
                            headerBitrateBps = [int]$formatStep.headerBitrateBps
                            headerSampleRateHz = [int]$formatStep.headerSampleRateHz
                            headerChannelMode = [string]$formatStep.headerChannelMode
                            headerMpegVersion = [string]$formatStep.headerMpegVersion
                        }
                        noOrphanWorkers = [bool]$orphansStep.workerGone
                    }
                } finally {
                    Stop-App $app
                    # The staged copy is proof scaffolding (like the asset-apps variant copies);
                    # the evidence is in the report, the worker JSON, and the screenshots. Free
                    # the disk immediately.
                    Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            'CastingManual' {
                # Fresh app copy per run; the deterministic fixture edge worker is staged OVER
                # the bundle's real worker script because the app hardcodes that path and has
                # no provider override seam. This scenario's catalog is therefore the
                # deterministic fixture, never the live Edge service; the evidence says so.
                $appDir = Join-Path $SmokeRoot 'casting-app'
                New-Item -ItemType Directory -Force -Path $appDir | Out-Null
                Invoke-BuildRobocopy -Name 'casting app staging' -ArgumentList @(
                    $PublishDir, $appDir,
                    '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
                    throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
                }
                $edgeWorkerDir = Join-Path $appDir 'workers/edge'
                $modeFile = Install-FixtureEdgeWorker -AppDir $appDir

                $dataRoot = Join-Path $SmokeRoot 'casting-data'
                if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                $bookInfo = New-WholeBookEpub -BookDir (Join-Path $SmokeRoot 'books') -LaunchDir (Join-Path $SmokeRoot 'book-launch')

                $app = Start-StoneText -DesktopName '' -AppDir $appDir -DataRoot $dataRoot -Tag 'casting-manual' `
                    -WorkingDirectory (Join-Path $SmokeRoot 'book-launch')
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'CastingManual'; ProcessId = $app.Pid; TimeoutSeconds = 540
                        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
                        WorkerModeFile = $modeFile
                    } -DesktopName ''
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 30

                    $freshStep = Get-EvidenceStep -Steps $job.steps -Name 'catalog-fresh'
                    $rolesStep = Get-EvidenceStep -Steps $job.steps -Name 'cast-roles'
                    $readyNoCatalogStep = Get-EvidenceStep -Steps $job.steps -Name 'readiness-before-catalog'
                    $readyBeforeStep = Get-EvidenceStep -Steps $job.steps -Name 'readiness-before-analysis'
                    $narratorStep = Get-EvidenceStep -Steps $job.steps -Name 'narrator-assigned'
                    $unknownStep = Get-EvidenceStep -Steps $job.steps -Name 'unknown-assigned'
                    $characterStep = Get-EvidenceStep -Steps $job.steps -Name 'character-assigned'
                    $preferenceStep = Get-EvidenceStep -Steps $job.steps -Name 'character-preference'
                    $reservationStep = Get-EvidenceStep -Steps $job.steps -Name 'reservation-attempt'
                    $otherOnStep = Get-EvidenceStep -Steps $job.steps -Name 'filter-other-on'
                    $ukOffStep = Get-EvidenceStep -Steps $job.steps -Name 'filter-uk-off'
                    $ukOnStep = Get-EvidenceStep -Steps $job.steps -Name 'filter-uk-on'
                    $otherOffStep = Get-EvidenceStep -Steps $job.steps -Name 'filter-other-off'
                    $firstReadyStep = Get-EvidenceStep -Steps $job.steps -Name 'first-ready'
                    $outageStep = Get-EvidenceStep -Steps $job.steps -Name 'stale-outage'
                    $restoredStep = Get-EvidenceStep -Steps $job.steps -Name 'restored-ready'
                    $mergedStep = Get-EvidenceStep -Steps $job.steps -Name 'review-merged'
                    $workerGoneStep = Get-EvidenceStep -Steps $job.steps -Name 'worker-exited-before-casting'

                    $assignmentsRetained =
                        ([string]$outageStep.assignments.narrator -eq 'en-US-AriaNeural (edge)') -and
                        ([string]$outageStep.assignments.unknown -eq 'en-GB-RyanNeural (edge)') -and
                        ([string]$outageStep.assignments.character -eq 'en-AU-NatashaNeural (edge)')

                    $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
                    $report.scenarios.CastingManual = [ordered]@{
                        book = $bookInfo
                        appPath = $appDir
                        release = [ordered]@{
                            stoneTextDllLastWriteUtc = (Get-Item (Join-Path $PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
                        }
                        catalog = [ordered]@{
                            mechanism = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
                            fixtureWorker = 'tests/fixtures/workers/edge_fixture_worker.py'
                            modeControl = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok / catalog-outage)'
                            fixtureStaged = ((Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')) -and (Test-Path $modeFile))
                            sourceRevision = 'fixture-edge-tts 1.0'
                            uiVoiceIdsFresh = $freshStep.uiVoiceIds
                            staleNoticeAfterFresh = [string]$freshStep.staleNotice
                        }
                        analysis = [ordered]@{
                            reviewRowsAfterAnalysis = [int]$mergedStep.rowsBefore
                            rowsMergedAway = ([int]$mergedStep.rowsBefore - [int]$mergedStep.rowsAfter)
                            survivorRowId = [string]$mergedStep.survivorId
                            workerExitedBeforeCasting = [bool]$workerGoneStep.workerGone
                        }
                        roles = [ordered]@{
                            roleRowIds = $rolesStep.roleRowIds
                            characterRowId = [string]$rolesStep.characterRowId
                            characterName = [string]$rolesStep.characterName
                            narratorAssignment = [string]$narratorStep.assignment
                            unknownAssignment = [string]$unknownStep.assignment
                            characterAssignment = [string]$characterStep.assignment
                            narratorAssigned = ([string]$narratorStep.assignment -eq 'en-US-AriaNeural (edge)')
                            unknownAssigned = ([string]$unknownStep.assignment -eq 'en-GB-RyanNeural (edge)')
                            characterAssigned = ([string]$characterStep.assignment -eq 'en-AU-NatashaNeural (edge)')
                            readinessBeforeAnalysis = [string]$readyBeforeStep.text
                            readinessBeforeCatalog = [string]$readyNoCatalogStep.text
                        }
                        preference = [ordered]@{
                            set = [string]$preferenceStep.set
                            readback = [string]$preferenceStep.readback
                            committed = ([string]$preferenceStep.readback -eq [string]$preferenceStep.set)
                        }
                        reservation = [ordered]@{
                            attemptedVoiceId = [string]$reservationStep.state.voiceId
                            ownerVoiceId = [string]$reservationStep.state.ownerVoiceId
                            checkboxDisabled = [bool]$reservationStep.state.checkboxDisabled
                            toggleThrew = [bool]$reservationStep.state.toggleThrew
                            toggleError = [string]$reservationStep.state.toggleError
                            containerSelectAttempted = [bool]$reservationStep.state.containerSelectAttempted
                            visualSelectionAfterForcedSelect = [ordered]@{
                                attemptedRowChecked = -not [bool]$reservationStep.state.attemptedStillUnchecked
                                ownerRowChecked = [bool]$reservationStep.state.ownerStillChecked
                            }
                            assignmentUnchanged = [bool]$reservationStep.state.assignmentUnchanged
                            ariaUncheckedAfterRoleRoundTrip = [bool]$reservationStep.state.ariaUncheckedAfterRoleRoundTrip
                            ryanCheckedAfterRoleRoundTrip = [bool]$reservationStep.state.ryanCheckedAfterRoleRoundTrip
                            ariaStillDisabled = [bool]$reservationStep.state.ariaStillDisabled
                            refused = (
                                [bool]$reservationStep.state.checkboxDisabled -and
                                [bool]$reservationStep.state.assignmentUnchanged -and
                                [bool]$reservationStep.state.ariaUncheckedAfterRoleRoundTrip -and
                                [bool]$reservationStep.state.ryanCheckedAfterRoleRoundTrip -and
                                [bool]$reservationStep.state.ariaStillDisabled)
                        }
                        filter = [ordered]@{
                            defaultOffered = $freshStep.uiVoiceIds
                            otherOnRevealed = (@($otherOnStep.uiVoiceIds) -contains 'en-AU-NatashaNeural')
                            ukOffVoiceIds = $ukOffStep.uiVoiceIds
                            ukOffHidUnowned = [bool]$ukOffStep.soniaHidden
                            ukOffKeptReserved = ([bool]$ukOffStep.ryanKeptVisible -and [bool]$ukOffStep.ariaKeptVisible -and [bool]$ukOffStep.ryanUnselectable -and [bool]$ukOffStep.ariaUnselectable)
                            ukOffReadinessUnchanged = [bool]$ukOffStep.readinessUnchanged
                            ukOnRestored = [bool]$ukOnStep.soniaRestored
                            ukOnOwnChoiceStillChecked = [bool]$ukOnStep.ownChoiceStillChecked
                            otherOffVoiceIds = $otherOffStep.uiVoiceIds
                            otherOffKeptOwnChoice = ([bool]$otherOffStep.ownChoiceKept -and [bool]$otherOffStep.assignmentRetained)
                            otherOffReadinessUnchanged = [bool]$otherOffStep.readinessUnchanged
                        }
                        readiness = [ordered]@{
                            beforeCatalog = [string]$readyNoCatalogStep.text
                            afterAssignments = [string]$firstReadyStep.readinessText
                        }
                        outage = [ordered]@{
                            staleNoticePresent = ([string]$outageStep.staleNotice).Length -gt 0
                            staleNoticeText = [string]$outageStep.staleNotice
                            readinessBlocked = (([string]$outageStep.readinessText) -like 'Not ready:*')
                            readinessText = [string]$outageStep.readinessText
                            assignmentsRetained = $assignmentsRetained
                            reservedStillBlocked = [bool]$outageStep.reservedStillBlocked
                            rowsRetained = ((@($outageStep.uiVoiceIds) -contains 'en-US-AriaNeural') -and (@($outageStep.uiVoiceIds) -contains 'en-GB-RyanNeural') -and (@($outageStep.uiVoiceIds) -contains 'en-AU-NatashaNeural'))
                        }
                        restore = [ordered]@{
                            staleNoticeCleared = ([string]$restoredStep.staleNotice -eq '')
                            readyText = [string]$restoredStep.readinessText
                            preferencePersisted = ([string]$restoredStep.preferenceReadback -eq 'Female')
                        }
                        worker = $job
                        exitCode = $exitCode
                        noOrphanWorkers = ($orphanPids.Count -eq 0)
                    }
                } finally {
                    Stop-App $app
                    Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            'CastingAutomatic' {
                # Opt-in automatic-casting sibling of CastingManual: identical staging (fresh
                # app copy, fixture edge worker over the bundle worker, catalog-ok mode) and
                # the same real offline BookNLP analysis, over a tiny engineered two-character
                # dialogue; the driver then exercises the automatic pass end to end.
                $appDir = Join-Path $SmokeRoot 'casting-automatic-app'
                New-Item -ItemType Directory -Force -Path $appDir | Out-Null
                Invoke-BuildRobocopy -Name 'casting automatic app staging' -ArgumentList @(
                    $PublishDir, $appDir,
                    '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
                if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
                    throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
                }
                $edgeWorkerDir = Join-Path $appDir 'workers/edge'
                $modeFile = Install-FixtureEdgeWorker -AppDir $appDir

                $dataRoot = Join-Path $SmokeRoot 'casting-automatic-data'
                if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
                New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
                $bookInfo = New-CastingAutomaticEpub -BookDir (Join-Path $SmokeRoot 'books') -LaunchDir (Join-Path $SmokeRoot 'book-launch')

                # The app and the UIA driver share the scenario's per-run ghost win32 desktop:
                # no user focus or input can reach either, and the run cannot steal focus back.
                $app = Start-StoneText -DesktopName $desktopName -AppDir $appDir -DataRoot $dataRoot -Tag 'casting-automatic' `
                    -WorkingDirectory (Join-Path $SmokeRoot 'book-launch')
                try {
                    $job = Invoke-WorkerOnDesktop -WorkerArgs @{
                        Scenario = 'CastingAutomatic'; ProcessId = $app.Pid; TimeoutSeconds = 540
                        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'
                        WorkerModeFile = $modeFile
                    } -DesktopName $desktopName
                    $exitCode = Wait-Exit -App $app -TimeoutSeconds 30

                    $freshStep = Get-EvidenceStep -Steps $job.steps -Name 'catalog-fresh'
                    $rolesStep = Get-EvidenceStep -Steps $job.steps -Name 'cast-roles'
                    $reviewStep = Get-EvidenceStep -Steps $job.steps -Name 'review-rows'
                    $workerGoneStep = Get-EvidenceStep -Steps $job.steps -Name 'worker-exited-before-casting'
                    $countStep = Get-EvidenceStep -Steps $job.steps -Name 'count-before'
                    $firstPassStep = Get-EvidenceStep -Steps $job.steps -Name 'first-pass'
                    $blockedStep = Get-EvidenceStep -Steps $job.steps -Name 'blocked-rows'
                    $poolStep = Get-EvidenceStep -Steps $job.steps -Name 'wide-pool'
                    $takeoverStep = Get-EvidenceStep -Steps $job.steps -Name 'takeover'
                    $recast1Step = Get-EvidenceStep -Steps $job.steps -Name 'recast-first'
                    $recast2Step = Get-EvidenceStep -Steps $job.steps -Name 'recast-repeat'
                    $workersGoneStep = Get-EvidenceStep -Steps $job.steps -Name 'workers-gone'

                    $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
                    $report.scenarios.CastingAutomatic = [ordered]@{
                        book = $bookInfo
                        appPath = $appDir
                        release = [ordered]@{
                            stoneTextDllLastWriteUtc = (Get-Item (Join-Path $PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
                        }
                        catalog = [ordered]@{
                            mechanism = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
                            fixtureWorker = 'tests/fixtures/workers/edge_fixture_worker.py'
                            modeControl = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok)'
                            fixtureStaged = ((Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')) -and (Test-Path $modeFile))
                            sourceRevision = 'fixture-edge-tts 1.0'
                            uiVoiceIdsFresh = $freshStep.uiVoiceIds
                        }
                        analysis = [ordered]@{
                            reviewRowNames = $reviewStep.names
                            characterRoleIds = $rolesStep.characterRoleIds
                            characterNames = $rolesStep.characterNames
                            workerExitedBeforeCasting = [bool]$workerGoneStep.workerGone
                        }
                        countBefore = [ordered]@{
                            text = [string]$countStep.text
                            fillCount = [int]$countStep.fillCount
                            positive = ([int]$countStep.fillCount -gt 0)
                        }
                        firstPass = [ordered]@{
                            roles = $firstPassStep.roles
                            blockedText = [string]$firstPassStep.blockedText
                            countText = [string]$firstPassStep.countText
                            filledCount = [int]$firstPassStep.filledCount
                            everyCharacterAutomatic = [bool]$firstPassStep.everyCharacterAutomatic
                            specialRolesNotChosen = [bool]$firstPassStep.specialRolesNotChosen
                            countConsistent = [bool]$firstPassStep.countConsistent
                            blockedEmpty = ([string]$firstPassStep.blockedText -eq '')
                        }
                        blocked = [ordered]@{
                            text = [string]$blockedStep.blockedText
                            blockedRoleId = [string]$blockedStep.blockedRoleId
                            blockedCharacterName = [string]$blockedStep.blockedCharacterName
                            nonEmpty = [bool]$blockedStep.nonEmpty
                            namesCharacter = [bool]$blockedStep.namesCharacter
                            remediesComplete = [bool]$blockedStep.remediesComplete
                            rowNotChosen = [bool]$blockedStep.rowNotChosen
                            rowHasProblem = [bool]$blockedStep.rowHasProblem
                        }
                        widePool = [ordered]@{
                            uiVoiceIds = $poolStep.uiVoiceIds
                            roles = $poolStep.roles
                            blockedText = [string]$poolStep.blockedText
                        }
                        takeover = [ordered]@{
                            voiceId = [string]$takeoverStep.voiceId
                            narratorBefore = [string]$takeoverStep.narratorBefore
                            narratorAssigned = ([string]$takeoverStep.narratorAssignment -eq (([string]$takeoverStep.voiceId) + ' (edge)'))
                            holderRoleId = [string]$takeoverStep.holderRoleId
                            holderBefore = [string]$takeoverStep.holderBefore
                            holderAfter = [string]$takeoverStep.holderAfter
                            holderChanged = [bool]$takeoverStep.holderChanged
                            holderStillAutomatic = [bool]$takeoverStep.holderStillAutomatic
                            othersKept = [bool]$takeoverStep.othersKept
                            pickerRowSelectable = [bool]$takeoverStep.pickerRowSelectable
                            rolesBefore = $takeoverStep.rolesBefore
                            rolesAfter = $takeoverStep.rolesAfter
                        }
                        recast = [ordered]@{
                            narratorAssignment = [string]$recast1Step.narratorAssignment
                            manualKept = [bool]$recast1Step.manualKept
                            allAutomatic = [bool]$recast1Step.allAutomatic
                            vector1 = [string]$recast1Step.vector
                            vector2 = [string]$recast2Step.vector
                            repeatIdentical = [bool]$recast2Step.repeatIdentical
                        }
                        worker = $job
                        exitCode = $exitCode
                        isolation = [ordered]@{
                            ghostDesktop = $desktopName
                            mechanism = 'the app and the UIA driver both start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
                            screenshots = 'captured by the driver from inside the ghost desktop; a headless desktop can yield black frames, so the JSON steps are the evidence of record'
                        }
                        noOrphanWorkers = (($orphanPids.Count -eq 0) -and [bool]$workersGoneStep.workerGone)
                    }
                } finally {
                    Stop-App $app
                    Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
        }
    } finally {
        [StoneTextSmoke.Launcher]::CloseDesktopHandle($desktopHandle)
    }
}

$foregroundAfter = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$report.foregroundAfter = $foregroundAfter.ToInt64()
# The user may legitimately switch windows during the run; a failure is only when a
# process launched by this smoke owns the user's foreground window.
$foregroundPid = [uint32]0
[void][StoneTextSmoke.Launcher]::GetWindowThreadProcessId($foregroundAfter, [ref]$foregroundPid)
$report.focusPreserved = ($script:smokePids -notcontains [int]$foregroundPid)
$report.finished = (Get-Date).ToString('o')

# The AppContainer profile is per-user contained state; it exists only for the smoke.
if ($script:containerUsed) {
    try { [StoneTextSmoke.Container]::DeleteProfile($script:containerName) } catch { }
}

$report | ConvertTo-Json -Depth 12 | Set-Content -Path (Join-Path $SmokeRoot 'smoke-report.json') -Encoding UTF8

Write-Host "Focus preserved: $($report.focusPreserved)"
$failed = -not $report.focusPreserved
foreach ($key in $report.scenarios.Keys) {
    $data = $report.scenarios[$key]
    switch ($key) {
        'ConfigFailure' { $ok = $data.worker.ok -and $data.exitCode -eq 1 -and $data.noWorkTreeCreated }
        'SecondCopy' { $ok = $data.secondWorker.ok -and $data.secondExitCode -eq 1 -and $data.firstStillRunning -and $data.lockHeldByFirst }
        'CrashRelease' { $ok = $data.lockHeldBeforeCrash -and $data.lockFreeAfterCrash -and $data.relaunchRunning -and $data.lockHeldAfterRelaunch }
        'ImportInteraction' { $ok = $data.worker.ok -and $data.exitCode -eq 0 }
        'ContainerProbe' { $ok = $data.deniedInside -and $data.controlOutsideConnected }
        'BookAnalysis' {
            $edits = $data.reviewEdits
            $ok = $data.worker.ok -and $data.exitCode -eq 0 `
                -and $data.workerExitedBeforeReview `
                -and $data.analyzeGatedAfterSuccess `
                -and $data.excludedChapter.absentFromInput -and $data.excludedChapter.absentFromSpans `
                -and $data.excludedChapter.absentFromModelInput `
                -and (@($data.reviewRows).Count -ge 1) -and $data.noOrphanWorkers `
                -and $data.peakAnalysisWorkDiskBytes -gt 0 `
                -and $data.reviewSampleCount -ge 2 `
                -and $data.attributionLimitation.present `
                -and $edits.rename.applied -and $edits.rename.countUnchanged `
                -and $edits.rename.aliasesUnchanged -and $edits.rename.rankUnchanged `
                -and $edits.rename.otherRowsUnchanged `
                -and $edits.merge.rowCountReduced -and $edits.merge.mergedRowsGone `
                -and $edits.merge.countSumPreserved -and $edits.merge.aliasUnionMatched `
                -and $edits.merge.survivorIsSmallestId -and $edits.merge.rankNotWorse `
                -and $edits.merge.otherRowsUnchanged `
                -and $edits.gates.noSelectionEditsDisabled -and $edits.gates.oneSelectedRenameOnly `
                -and $edits.gates.twoSelectedMergeOnly -and $edits.gates.clearedAfterMerge `
                -and $edits.noRerunAfterEdits
        }
        'AnalysisAssets' {
            $ok = $data.missing.worker.ok -and $data.missing.failureText -match 'Missing worker bundle assets' `
                -and $data.missing.analyzeGated `
                -and $data.corrupt.worker.ok -and $data.corrupt.failureText -match 'failed verification' `
                -and $data.corrupt.analyzeGated
        }
        'AnalysisInterrupt' {
            $ok = $data.cancel.worker.ok -and $data.cancel.workerSeen -and $data.cancel.workerExited -and $data.cancel.noCommittedResult -and $data.cancel.analyzeGated `
                -and $data.kill.worker.ok -and $data.kill.workerSeen `
                -and $data.kill.killIssued -and $data.kill.appExitConfirmed -and -not $data.kill.alreadyExitedBeforeKill `
                -and $data.kill.workerExited -and $data.kill.noLateResult `
                -and $data.shutdown.worker.ok -and $data.shutdown.workerSeen -and $data.shutdown.exitCode -eq 0 `
                -and $data.shutdown.workerExited -and $data.shutdown.noCommittedResult
        }
        'EdgePreview' {
            $format = $data.format
            $mp3Bytes = [long]$data.playback.mp3.bytes
            $ok = $data.worker.ok -and $data.exitCode -eq 0 `
                -and $data.prerequisite.liveServiceReachable -and $data.prerequisite.mediaDevicePresent `
                -and $data.catalog.uiRowCount -gt 0 -and $data.catalog.workerVoiceCount -gt 0 `
                -and $data.catalog.sourceRevision -and ($data.catalog.staleNotice -eq '') `
                -and $data.cancel.aWorkerSeen -and $data.cancel.aWorkerExited `
                -and (-not $data.cancel.aCommittedBeforeCancelClick) `
                -and (-not $data.cancel.aPartOrOutputLeft) -and $data.cancel.bCommitted `
                -and $data.release.previousFilePresent -and $data.release.previousFileDeleted `
                -and $data.release.newFileCommitted `
                -and ($mp3Bytes -gt 0) `
                -and $data.playback.wav.mediaOpened -and ($data.playback.wav.durationSeconds -gt 0) -and $data.playback.wav.positionAdvanced `
                -and $data.playback.wav.copyReleasedAfterClose `
                -and ($format.frames -gt 0) -and ($format.headerSampleRateHz -eq 24000) `
                -and ($format.headerChannelMode -eq 'mono') -and ($format.headerBitrateBps -eq 96000) `
                -and ($format.arithmeticBitrateBps -ge 94000) -and ($format.arithmeticBitrateBps -le 98000) `
                -and $data.noOrphanWorkers
        }
        'CastingManual' {
            $roles = $data.roles
            $reservation = $data.reservation
            $filter = $data.filter
            $readiness = $data.readiness
            $outage = $data.outage
            $restore = $data.restore
            $ok = $data.worker.ok -and $data.exitCode -eq 0 `
                -and $data.catalog.fixtureStaged -and ($data.catalog.staleNoticeAfterFresh -eq '') `
                -and $data.analysis.workerExitedBeforeCasting `
                -and $roles.narratorAssigned -and $roles.unknownAssigned -and $roles.characterAssigned `
                -and $data.preference.committed `
                -and $reservation.checkboxDisabled -and $reservation.refused `
                -and $filter.otherOnRevealed -and $filter.ukOffHidUnowned -and $filter.ukOffKeptReserved `
                -and $filter.ukOffReadinessUnchanged -and $filter.ukOnRestored -and $filter.ukOnOwnChoiceStillChecked `
                -and $filter.otherOffKeptOwnChoice -and $filter.otherOffReadinessUnchanged `
                -and ($readiness.beforeCatalog -like 'Not ready:*') `
                -and ($readiness.afterAssignments -eq 'The cast is ready.') `
                -and $outage.staleNoticePresent -and $outage.readinessBlocked -and $outage.assignmentsRetained `
                -and $outage.reservedStillBlocked -and $outage.rowsRetained `
                -and $restore.staleNoticeCleared -and ($restore.readyText -eq 'The cast is ready.') `
                -and $restore.preferencePersisted `
                -and $data.noOrphanWorkers
        }
        'CastingAutomatic' {
            $first = $data.firstPass
            $blocked = $data.blocked
            $takeover = $data.takeover
            $recast = $data.recast
            $ok = $data.worker.ok -and $data.exitCode -eq 0 `
                -and $data.catalog.fixtureStaged `
                -and $data.analysis.workerExitedBeforeCasting `
                -and $data.countBefore.positive `
                -and $first.everyCharacterAutomatic -and $first.specialRolesNotChosen -and $first.countConsistent -and $first.blockedEmpty `
                -and $blocked.nonEmpty -and $blocked.namesCharacter -and $blocked.remediesComplete `
                -and $blocked.rowNotChosen -and $blocked.rowHasProblem `
                -and $takeover.narratorAssigned -and $takeover.pickerRowSelectable `
                -and $takeover.holderChanged -and $takeover.holderStillAutomatic -and $takeover.othersKept `
                -and $recast.manualKept -and $recast.allAutomatic -and $recast.repeatIdentical `
                -and $data.noOrphanWorkers
        }
    }
    Write-Host "Scenario ${key}: $(if ($ok) { 'PASS' } else { 'FAIL' })"
    if (-not $ok) { $failed = $true }
}
if ($failed) { exit 1 }
Write-Host 'All smoke scenarios passed.'
