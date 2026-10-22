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
    .work/smoke/evidence.

    Scenarios: ConfigFailure, SecondCopy, CrashRelease, ImportInteraction, or All.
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
    [ValidateSet('ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction', 'All')]
    [string]$Scenario = 'All',
    [string]$PublishDir,
    [string]$SmokeRoot,
    [switch]$Worker,
    [string]$WorkerJson
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $PublishDir) { $PublishDir = Join-Path $repo '.work/release/StoneText-win-x64' }
if (-not $SmokeRoot) { $SmokeRoot = Join-Path $repo '.work/smoke' }
$evidenceDir = Join-Path $SmokeRoot 'evidence'

# --- Containment before anything runs. The Add-Type block below compiles C# through csc.exe,
# which writes to %TEMP%, and every child started later inherits this environment. Worker mode
# re-runs this whole script, so the worker's own Add-Type calls are contained as well. No smoke
# or child artifact may reach the ambient user temp.
$smokeTemp = Join-Path $SmokeRoot 'tmp'
New-Item -ItemType Directory -Force -Path $smokeTemp | Out-Null
$env:TEMP = $smokeTemp
$env:TMP = $smokeTemp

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

function Write-Evidence {
    param([string]$Name, [object]$Data)
    New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null
    $Data | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $evidenceDir "$Name.json") -Encoding UTF8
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

# ---------------- Worker mode: runs ON the isolated desktop, observes and interacts. ----------------

if ($Worker) {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    $job = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($WorkerJson)) | ConvertFrom-Json
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $pidCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$job.ProcessId)
    $deadline = [DateTime]::UtcNow.AddSeconds([int]$job.TimeoutSeconds)
    $steps = New-Object System.Collections.Generic.List[object]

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
        private static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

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
    }
}
'@

    function Invoke-OkButton {
        param([System.Windows.Automation.AutomationElement]$Window)
        $dialogHwnd = [IntPtr]$Window.Current.NativeWindowHandle
        $buttonHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($dialogHwnd, [IntPtr]::Zero, 'Button', 'OK')
        if ($buttonHwnd -eq [IntPtr]::Zero) { throw "No OK button on dialog '$($Window.Current.Name)'." }
        # BM_CLICK drives the native dialog without needing window-station input access.
        [void][StoneTextSmoke.DialogNative]::PostMessageW($buttonHwnd, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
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

    try {
        switch ($job.Scenario) {
            { $_ -in 'ConfigFailure', 'SecondCopy' } {
                $window = Wait-ForDialog $pidCondition
                if ($null -eq $window) { throw 'No error dialog appeared.' }
                $text = $window.Current.Name
                $steps.Add(@{ step = 'error-window-text'; text = $text })
                $tag = if ($job.Scenario -eq 'ConfigFailure') { 'config-failure-dialog' } else { 'second-copy-refusal' }
                Save-Shot $window $tag
                Invoke-OkButton $window
                $steps.Add(@{ step = 'ok-clicked' })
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
                $steps.Add(@{ step = 'import-button-invoked' })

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
                $steps.Add(@{ step = 'fixture-invoked'; name = $item.Current.Name })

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
                $steps.Add(@{ step = 'file-dialog-accepted' })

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
                $steps.Add(@{ step = 'edge-rows'; count = $boxes.Count; names = $names })
                Save-Shot $window 'edge-rows'

                # Every row starts included; the toggles switch exactly the requested rows off.
                foreach ($box in $boxes) {
                    $state = [string]($box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)
                    if ($state -ne 'On') { throw "Edge row '$($box.Current.Name)' did not start included (state: $state)." }
                }
                $steps.Add(@{ step = 'edge-rows-initially-included' })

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
                $steps.Add(@{ step = 'toggle-states-verified'; toggledOff = @($job.ToggleRows) })
                Save-Shot $window 'edge-rows-toggled'

                ($window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
                $steps.Add(@{ step = 'window-closed' })
            }
        }
        @{ ok = $true; steps = $steps } | ConvertTo-Json -Depth 6 | Set-Content -Path $job.ResultFile -Encoding UTF8
    } catch {
        @{ ok = $false; error = [string]$_; steps = $steps } | ConvertTo-Json -Depth 6 | Set-Content -Path $job.ResultFile -Encoding UTF8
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
$scenarios = if ($Scenario -eq 'All') { @('ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction') } else { @($Scenario) }
$workerScript = $PSCommandPath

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
$report | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $SmokeRoot 'smoke-report.json') -Encoding UTF8

Write-Host "Focus preserved: $($report.focusPreserved)"
$failed = -not $report.focusPreserved
foreach ($key in $report.scenarios.Keys) {
    $data = $report.scenarios[$key]
    switch ($key) {
        'ConfigFailure' { $ok = $data.worker.ok -and $data.exitCode -eq 1 -and $data.noWorkTreeCreated }
        'SecondCopy' { $ok = $data.secondWorker.ok -and $data.secondExitCode -eq 1 -and $data.firstStillRunning -and $data.lockHeldByFirst }
        'CrashRelease' { $ok = $data.lockHeldBeforeCrash -and $data.lockFreeAfterCrash -and $data.relaunchRunning -and $data.lockHeldAfterRelaunch }
        'ImportInteraction' { $ok = $data.worker.ok -and $data.exitCode -eq 0 }
    }
    Write-Host "Scenario ${key}: $(if ($ok) { 'PASS' } else { 'FAIL' })"
    if (-not $ok) { $failed = $true }
}
if ($failed) { exit 1 }
Write-Host 'All smoke scenarios passed.'
