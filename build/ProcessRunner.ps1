<#
.SYNOPSIS
    One bounded process-tree runner shared by the build, bundle, and smoke scripts.

.DESCRIPTION
    Every child this repository starts — compilers, restore, downloads, robocopy, python
    probes, the app itself — runs through here with a finite positive wall-clock deadline.
    The child is associated with a kill-on-close Job Object immediately after start, so the
    whole tree (children and grandchildren) dies on deadline expiry and if this runner itself
    dies. Deadline expiry is a named failure: no exit code, no output, no success path.

    The outer tool timeout stays supplementary; this runner owns enforcement.
#>

if (-not ('StoneText.Build.TreeJob' -as [type])) {
    # PowerShell 7 compiles this in memory through Roslyn, so the source form is free to be
    # whatever reads best; the declarations stay C# 5 shapes because they are interop structs.
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

namespace StoneText.Build
{
    public static class TreeJob
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount,
                ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public static IntPtr CreateKillOnClose()
        {
            IntPtr handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle == IntPtr.Zero)
            {
                throw new Exception("Could not create the bounded-runner job object: Win32 error " + Marshal.GetLastWin32Error());
            }
            JOBOBJECT_BASIC_LIMIT_INFORMATION basic = new JOBOBJECT_BASIC_LIMIT_INFORMATION();
            basic.LimitFlags = JobObjectLimitKillOnJobClose;
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation = basic;
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
            {
                Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
            }
            return handle;
        }

        public static void Assign(IntPtr job, IntPtr process)
        {
            if (!AssignProcessToJobObject(job, process))
            {
                Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
            }
        }

        public static void Terminate(IntPtr job)
        {
            TerminateJobObject(job, unchecked((uint)-1));
        }

        public static void Close(IntPtr job)
        {
            CloseHandle(job);
        }
    }
}
"@ | Out-Null
}

function Format-TreeArgument {
    param([string]$Value)
    if ($Value -and $Value.Contains(' ')) { return '"' + $Value + '"' }
    return $Value
}

# Formats a captured stream as a bounded tail for inclusion in a failure message. The full
# content always goes to the caller's stdout/stderr files; the message only needs the signal.
function Format-RunnerDiagnostics {
    param([string]$Label, [string]$Text, [int]$MaxChars = 2000)
    if (-not $Text) { return '' }
    $tail = $Text
    if ($tail.Length -gt $MaxChars) { $tail = '... ' + $tail.Substring($tail.Length - $MaxChars) }
    return "`n${Label} (tail):`n$tail"
}

<#
.SYNOPSIS
    Starts one child with a hard wall-clock deadline and kill-on-close job ownership.

.OUTPUT
    Handle object: pass to Wait-TreeProcess. Pipe capture is opt-in via StdoutFile/StderrFile;
    without them the child inherits the caller's console.
#>
function Start-TreeProcess {
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory = $true)] [string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory,
        [Parameter(Mandatory = $true)] [ValidateRange(1, [int]::MaxValue)] [int]$DeadlineSeconds,
        [string]$StdoutFile,
        [string]$StderrFile
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $quoted = @($ArgumentList | ForEach-Object { Format-TreeArgument $_ })
    $psi.Arguments = ($quoted -join ' ')
    $psi.UseShellExecute = $false
    # CreateNoWindow keeps a hidden CLI launch from flashing a console on the user's desktop.
    $psi.CreateNoWindow = $true
    if ($StdoutFile) { $psi.RedirectStandardOutput = $true }
    if ($StderrFile) { $psi.RedirectStandardError = $true }
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }

    $process = [System.Diagnostics.Process]::Start($psi)
    # Associate before any meaningful child work; the job owns the whole tree from here on and
    # dies with this runner, so no descendant outlives the parent even on an aborted runner.
    $job = [StoneText.Build.TreeJob]::CreateKillOnClose()
    try {
        [void]$process.Handle
        [StoneText.Build.TreeJob]::Assign($job, $process.Handle)
    } catch {
        [StoneText.Build.TreeJob]::Terminate($job)
        try { $process.Kill(); $process.WaitForExit(5000) | Out-Null } catch [SystemException] {
            Write-Verbose "cleanup only: $($_.Exception.Message)"
        }
        [StoneText.Build.TreeJob]::Close($job)
        $process.Dispose()
        throw
    }

    $stdoutTask = $null
    $stderrTask = $null
    if ($StdoutFile) { $stdoutTask = $process.StandardOutput.ReadToEndAsync() }
    if ($StderrFile) { $stderrTask = $process.StandardError.ReadToEndAsync() }

    return [pscustomobject]@{
        Process     = $process
        Job         = $job
        Deadline    = [DateTime]::UtcNow.AddSeconds($DeadlineSeconds)
        DeadlineSet = $DeadlineSeconds
        FilePath    = $FilePath
        StdoutFile  = $StdoutFile
        StderrFile  = $StderrFile
        StdoutTask  = $stdoutTask
        StderrTask  = $stderrTask
    }
}

<#
.SYNOPSIS
    Waits for the child within its deadline; expiry terminates the whole tree and throws a
    named deadline failure. Returns [pscustomobject]@{ ExitCode; StdOut; StdErr }.
#>
function Wait-TreeProcess {
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory = $true)] $Handle
    )

    try {
        while ($true) {
            if ($Handle.Process.WaitForExit(250)) { break }
            if ([DateTime]::UtcNow -ge $Handle.Deadline) {
                [StoneText.Build.TreeJob]::Terminate($Handle.Job)
                if (-not $Handle.Process.WaitForExit(10000)) {
                    throw ("Tree runner: child '{0}' ignored job termination after its {1}s deadline expired." -f $Handle.FilePath, $Handle.DeadlineSet)
                }
                # The dead tree releases the pipes, so the reads finish; salvage whatever the
                # child managed to emit before the deadline as diagnostics only. The named
                # failure below still fails the step: none of this output counts as a result.
                $salvaged = ''
                try {
                    $stdout = ''
                    $stderr = ''
                    if ($Handle.StdoutTask -and $Handle.StdoutTask.Wait(5000)) { $stdout = $Handle.StdoutTask.Result }
                    if ($Handle.StderrTask -and $Handle.StderrTask.Wait(5000)) { $stderr = $Handle.StderrTask.Result }
                    if ($Handle.StdoutFile) { Set-Content -Path $Handle.StdoutFile -Value $stdout -Encoding UTF8 }
                    if ($Handle.StderrFile) { Set-Content -Path $Handle.StderrFile -Value $stderr -Encoding UTF8 }
                    $salvaged = (Format-RunnerDiagnostics 'captured stdout' $stdout) + (Format-RunnerDiagnostics 'captured stderr' $stderr)
                } catch [SystemException] {
                    Write-Verbose "cleanup only: $($_.Exception.Message)"
                }
                throw ("DEADLINE EXPIRED: '{0}' passed its {1}s wall-clock deadline; the process tree was terminated and nothing it produced counts as a result.{2}" -f $Handle.FilePath, $Handle.DeadlineSet, $salvaged)
            }
        }

        $stdout = ''
        $stderr = ''
        if ($Handle.StdoutTask) { $stdout = $Handle.StdoutTask.GetAwaiter().GetResult() }
        if ($Handle.StderrTask) { $stderr = $Handle.StderrTask.GetAwaiter().GetResult() }
        if ($Handle.StdoutFile) { Set-Content -Path $Handle.StdoutFile -Value $stdout -Encoding UTF8 }
        if ($Handle.StderrFile) { Set-Content -Path $Handle.StderrFile -Value $stderr -Encoding UTF8 }

        return [pscustomobject]@{ ExitCode = $Handle.Process.ExitCode; StdOut = $stdout; StdErr = $stderr }
    } finally {
        # The job handle closes last: kill-on-close reaps anything the child left behind.
        [StoneText.Build.TreeJob]::Close($Handle.Job)
        $Handle.Process.Dispose()
    }
}

<#
.SYNOPSIS
    Start + wait in one call; throws a named failure on deadline expiry.
#>
function Invoke-TreeProcess {
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory = $true)] [string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory,
        [Parameter(Mandatory = $true)] [ValidateRange(1, [int]::MaxValue)] [int]$DeadlineSeconds,
        [string]$StdoutFile,
        [string]$StderrFile
    )

    $handle = Start-TreeProcess -FilePath $FilePath -ArgumentList $ArgumentList `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile:$StdoutFile -StderrFile:$StderrFile
    return Wait-TreeProcess -Handle $handle
}

<#
.SYNOPSIS
    Proves the deadline refuses to let a result through and that it reaps the whole tree: a
    fixture child starts a grandchild, the deadline fires, and both must be gone.
#>
function Invoke-TreeRunnerSelfTest {
    $probeDir = Join-Path ([System.IO.Path]::GetTempPath()) ('tree-runner-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $probeDir | Out-Null
    $childScript = Join-Path $probeDir 'child.cmd'
    Set-Content -Path $childScript -Value "start /b cmd /c ping -n 60 127.0.0.1 > NUL`r`nping -n 60 127.0.0.1 > NUL" -Encoding ASCII

    $handle = Start-TreeProcess -FilePath 'cmd.exe' -ArgumentList @('/c', $childScript) -DeadlineSeconds 3
    $childPid = $handle.Process.Id
    $pids = @($childPid)
    # The grandchild must exist before the deadline fires, or the proof covers one process only.
    for ($i = 0; $i -lt 20 -and $pids.Count -eq 1; $i++) {
        Start-Sleep -Milliseconds 250
        $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $childPid" -ErrorAction SilentlyContinue)
        $pids = @($childPid) + @($children | ForEach-Object { [int]$_.ProcessId })
    }
    if ($pids.Count -eq 1) {
        Stop-TreeHandle $handle
        throw 'Tree runner self-test: the fixture grandchild never appeared, so tree reaping is unproven.'
    }

    # Expiry must be a named failure: a wait that returns a result here has lost the bound.
    $deadline = ''
    try { Wait-TreeProcess -Handle $handle | Out-Null } catch { $deadline = [string]$_.Exception.Message }
    if ($deadline -notlike 'DEADLINE EXPIRED*') { throw "Tree runner self-test: the deadline did not fail the wait: '$deadline'" }

    for ($i = 0; $i -lt 60 -and (Get-Process -Id $pids -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 250 }
    Remove-Item $probeDir -Recurse -Force -ErrorAction SilentlyContinue
    if (Get-Process -Id $pids -ErrorAction SilentlyContinue) { throw "Tree runner self-test: $($pids -join ', ') survived the deadline kill." }
    Write-Host "Tree runner self-test passed: the deadline failed the wait and reaped processes $($pids -join ', ')."
}

function Stop-TreeHandle {
    param($Handle)
    try { [StoneText.Build.TreeJob]::Terminate($Handle.Job) } catch [SystemException] {
        Write-Verbose "cleanup only: $($_.Exception.Message)"
    }
    try { [void]$Handle.Process.WaitForExit(5000) } catch [SystemException] {
        Write-Verbose "cleanup only: $($_.Exception.Message)"
    }
    try { [StoneText.Build.TreeJob]::Close($Handle.Job) } catch [SystemException] {
        Write-Verbose "cleanup only: $($_.Exception.Message)"
    }
    $Handle.Process.Dispose()
}
