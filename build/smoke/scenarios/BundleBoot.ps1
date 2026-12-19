<#
.SYNOPSIS
    BundleBoot: verifies relocated self-contained portable bundle boot, DOTNET_ROOT isolation,
    zero writes into the application folder, offline worker + FFmpeg probes, single-instance
    refusal, and invalid-config refusal.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] $Context
)

$ErrorActionPreference = 'Stop'

$workDir = Join-Path $Context.SmokeRoot 'bundle-boot'
$appDir = Join-Path $workDir 'Stöne Böök Äpp'
$app2Dir = Join-Path $workDir 'app2-junction'
$dataRoot = Join-Path $workDir 'Däta Røøt'
$cwd = Join-Path $workDir 'neutral cwd'
$logDir = Join-Path $workDir 'logs'

# Clean any prior scratch (remove junction without traversing its target).
if (Test-Path -LiteralPath $app2Dir) { [System.IO.Directory]::Delete($app2Dir) }
foreach ($dir in @($dataRoot, $cwd, $logDir)) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

# Stage a clean copy of the portable bundle at the spaced non-ASCII path (excluding user data/).
Invoke-Robocopy -Name 'bundle boot staging' `
    -Source $Context.PublishDir -Destination $appDir `
    -ArgumentList @('/MIR', '/XD', 'data', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') `
    -DeadlineSeconds 600

foreach ($required in @(
        'StoneText.exe',
        'runtime/booknlp/python.exe',
        'workers/booknlp/worker.py',
        'runtime/ffmpeg/ffmpeg.exe',
        'models/spacy/en_core_web_sm/config.cfg'
    )) {
    if (-not (Test-Path -LiteralPath (Join-Path $appDir $required) -PathType Leaf)) {
        throw "publish output has no $required; run build/Invoke-Assemble.ps1 first"
    }
}

function Write-BootConfig {
    param([string]$TargetAppDir, [string]$TargetDataRoot)
    $normalized = $TargetDataRoot.Replace('\', '/').TrimEnd('/')
    $json = @"
{
  "schema_version": 8,
  "data_root": "$normalized",
  "edge": { "concurrency": 2 },
  "phonon": { "device": "cpu", "cpu_threads": 4, "gpu_requests": 2 },
  "omnivoice": { "gpu_requests": 1 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "chapter_gap_ms": 5000, "silence_removal_enabled": false },
  "log": { "level": "info" }
}
"@
    [System.IO.File]::WriteAllText((Join-Path $TargetAppDir 'config.json'), $json, (New-Object System.Text.UTF8Encoding($false)))
}

function Get-FileSha256 {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

$pinnedFiles = @(
    'StoneText.exe'
    'runtime/booknlp/python.exe'
    'workers/booknlp/worker.py'
    'models/spacy/en_core_web_sm/config.cfg'
)

function Get-TreeSnapshot {
    param([string]$Root)
    $fullRoot = (Get-Item -LiteralPath $Root).FullName
    $files = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $fullRoot -Recurse -File -Force -ErrorAction SilentlyContinue)) {
        $rel = $file.FullName.Substring($fullRoot.Length).TrimStart('\', '/') -replace '\\', '/'
        $files[$rel] = [int64]$file.Length
    }
    $hashes = @{}
    foreach ($rel in $pinnedFiles) {
        $hashes[$rel] = Get-FileSha256 (Join-Path $fullRoot ($rel -replace '/', '\'))
    }
    return @{ Files = $files; Hashes = $hashes }
}

function Test-DataLockHeld {
    param([string]$Root)
    try {
        $stream = [System.IO.File]::Open((Join-Path $Root '.stonetext.lock'), 'Open', 'ReadWrite', 'None')
        $stream.Dispose()
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        return $true
    }
}

function Read-LogText {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    try {
        $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
        try {
            $reader = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8)
            return $reader.ReadToEnd().Trim()
        } finally {
            $fs.Dispose()
        }
    } catch {
        return ''
    }
}

function Start-GhostApp {
    param([string]$DesktopName, [string]$LaunchDir, [string]$WorkingDir, [string]$Tag)
    $stdoutFile = Join-Path $logDir "$Tag.stdout.log"
    $stderrFile = Join-Path $logDir "$Tag.stderr.log"
    $savedHfHome = $env:HF_HOME
    $savedHfHub = $env:HF_HUB_CACHE
    Remove-Item env:HF_HOME, env:HF_HUB_CACHE -ErrorAction SilentlyContinue
    try {
        $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
            $DesktopName,
            (Join-Path $LaunchDir 'StoneText.exe'),
            '',
            $WorkingDir,
            $stdoutFile,
            $stderrFile)
    } finally {
        if ($null -ne $savedHfHome) { $env:HF_HOME = $savedHfHome }
        if ($null -ne $savedHfHub) { $env:HF_HUB_CACHE = $savedHfHub }
    }
    $job = [StoneText.Build.TreeJob]::CreateKillOnClose()
    try {
        [StoneText.Build.TreeJob]::Assign($job, [IntPtr]$handles[0])
    } catch {
        [StoneTextSmoke.Launcher]::Kill($handles[0])
        [StoneTextSmoke.Launcher]::Close($handles[0])
        [StoneText.Build.TreeJob]::Close($job)
        throw
    }
    $Context.LaunchedPids.Add([int]$handles[1])
    return @{
        Handle     = $handles[0]
        Pid        = [int]$handles[1]
        Job        = $job
        Tag        = $Tag
        StdoutFile = $stdoutFile
        StderrFile = $stderrFile
    }
}

function Stop-GhostApp {
    param([hashtable]$App)
    if ($null -eq $App) { return }
    try {
        if ($null -eq [StoneTextSmoke.Launcher]::ExitCode($App.Handle)) {
            [StoneText.Build.TreeJob]::Terminate($App.Job)
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            while ([DateTime]::UtcNow -lt $deadline) {
                if ($null -ne [StoneTextSmoke.Launcher]::ExitCode($App.Handle)) { break }
                Start-Sleep -Milliseconds 100
            }
        }
    } finally {
        [StoneText.Build.TreeJob]::Close($App.Job)
        [StoneTextSmoke.Launcher]::Close($App.Handle)
    }
}

function Wait-AppWindow {
    param([IntPtr]$DesktopHandle, [hashtable]$App, [int]$TimeoutSeconds = 30)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $windows = @([StoneTextSmoke.Launcher]::GetProcessWindows($DesktopHandle, $App.Pid))
        if ($windows.Count -gt 0) { return $windows }
        $code = [StoneTextSmoke.Launcher]::ExitCode($App.Handle)
        if ($null -ne $code) {
            throw "$($App.Tag) exited prematurely (exit $code) before showing a window. stderr: $(Read-LogText $App.StderrFile)"
        }
        Start-Sleep -Milliseconds 150
    }
    throw "$($App.Tag) did not show a window within ${TimeoutSeconds}s. stderr: $(Read-LogText $App.StderrFile)"
}

function Wait-AppExit {
    param([hashtable]$App, [int]$TimeoutSeconds = 20)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $code = [StoneTextSmoke.Launcher]::ExitCode($App.Handle)
        if ($null -ne $code) { return [int]$code }
        Start-Sleep -Milliseconds 100
    }
    throw "$($App.Tag) did not exit within ${TimeoutSeconds}s."
}

function Invoke-BookNlpHandshake {
    param([string]$BundleDir)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $BundleDir 'runtime/booknlp/python.exe'
    $psi.ArgumentList.Add('-B')
    $psi.ArgumentList.Add('-I')
    $psi.ArgumentList.Add('-X')
    $psi.ArgumentList.Add('utf8')
    $psi.ArgumentList.Add((Join-Path $BundleDir 'workers/booknlp/worker.py'))
    $psi.WorkingDirectory = $BundleDir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.Environment['HF_HOME'] = Join-Path $BundleDir 'models/huggingface'
    [void]$psi.Environment.Remove('HF_HUB_CACHE')
    $psi.Environment['HF_HUB_OFFLINE'] = '1'
    $psi.Environment['TRANSFORMERS_OFFLINE'] = '1'

    $proc = [System.Diagnostics.Process]::Start($psi)
    $job = [StoneText.Build.TreeJob]::CreateKillOnClose()
    try {
        [StoneText.Build.TreeJob]::Assign($job, $proc.Handle)
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $lineTask = $proc.StandardOutput.ReadLineAsync()
        if (-not $lineTask.Wait(30000)) {
            [StoneText.Build.TreeJob]::Terminate($job)
            throw 'BookNLP worker did not emit started handshake within 30s.'
        }
        $line = $lineTask.Result
        if ([string]::IsNullOrWhiteSpace($line)) {
            throw "BookNLP worker closed stdout before started handshake. stderr: $($stderrTask.GetAwaiter().GetResult())"
        }
        $msg = $line | ConvertFrom-Json
        if ([int]$msg.protocol -ne 1 -or [string]$msg.event -ne 'started') {
            throw "Unexpected BookNLP handshake line: $line"
        }
        $proc.StandardInput.WriteLine('{"protocol":1,"id":"boot-shutdown","op":"shutdown"}')
        $proc.StandardInput.Flush()
        $proc.StandardInput.Close()
        if (-not $proc.WaitForExit(15000)) {
            [StoneText.Build.TreeJob]::Terminate($job)
            throw 'BookNLP worker did not exit within 15s after shutdown request.'
        }
        if ($proc.ExitCode -ne 0) {
            throw "BookNLP worker exited with $($proc.ExitCode). stderr: $($stderrTask.GetAwaiter().GetResult())"
        }
    } finally {
        [StoneText.Build.TreeJob]::Close($job)
        $proc.Dispose()
    }
}

$desktopName = 'StoneTextSmoke-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$desktopHandle = [StoneTextSmoke.Launcher]::CreateDesktop($desktopName)

try {
    # ---- Phase A: Relocated boot + offline worker handshake + FFmpeg probe + zero app-folder writes ----
    Write-BootConfig -TargetAppDir $appDir -TargetDataRoot $dataRoot
    $before = Get-TreeSnapshot -Root $appDir

    $first = Start-GhostApp -DesktopName $desktopName -LaunchDir $appDir -WorkingDir $cwd -Tag 'boot-clean'
    try {
        $windows = Wait-AppWindow -DesktopHandle $desktopHandle -App $first -TimeoutSeconds 30
        $lockDeadline = [DateTime]::UtcNow.AddSeconds(15)
        while (-not (Test-DataLockHeld $dataRoot) -and [DateTime]::UtcNow -lt $lockDeadline) {
            Start-Sleep -Milliseconds 150
        }
        if (-not (Test-DataLockHeld $dataRoot)) {
            throw "Data lock under '$dataRoot' was not held by running app. stderr: $(Read-LogText $first.StderrFile)"
        }
        foreach ($hwnd in $windows) { [void][StoneTextSmoke.Launcher]::PostClose($hwnd) }
        $cleanExit = Wait-AppExit -App $first -TimeoutSeconds 20
        if ($cleanExit -ne 0) {
            throw "Clean shutdown expected exit 0, got $cleanExit. stderr: $(Read-LogText $first.StderrFile)"
        }
    } finally {
        Stop-GhostApp $first
    }

    $appLogs = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'logs') -File -Filter 'stonetext-*.log' -ErrorAction SilentlyContinue)
    if ($appLogs.Count -eq 0) {
        throw "Expected application log file under '$dataRoot\logs', found none."
    }

    Invoke-BookNlpHandshake -BundleDir $appDir

    # Verify relocated bundled FFmpeg works with an empty PATH and carries libopus.
    $emptyPath = Join-Path $Context.TempDir 'bundle-boot-empty-path'
    New-Item -ItemType Directory -Force -Path $emptyPath | Out-Null
    $savedPath = $env:PATH
    $env:PATH = $emptyPath
    try {
        $ff = Invoke-TreeProcess -FilePath (Join-Path $appDir 'runtime/ffmpeg/ffmpeg.exe') `
            -ArgumentList @('-hide_banner', '-version') -DeadlineSeconds 30 `
            -StdoutFile (Join-Path $logDir 'ffmpeg.out') -StderrFile (Join-Path $logDir 'ffmpeg.err')
    } finally {
        $env:PATH = $savedPath
    }
    if ($ff.ExitCode -ne 0 -or -not $ff.StdOut.Contains('libopus')) {
        throw "Bundled FFmpeg probe failed (exit $($ff.ExitCode), libopus=$($ff.StdOut.Contains('libopus')))."
    }

    # Verify zero writes into the relocated application folder.
    $after = Get-TreeSnapshot -Root $appDir
    $added = @($after.Files.Keys | Where-Object { $_ -ne 'config.json' -and -not $before.Files.ContainsKey($_) })
    $removed = @($before.Files.Keys | Where-Object { $_ -ne 'config.json' -and -not $after.Files.ContainsKey($_) })
    $changed = @($after.Files.Keys | Where-Object { $_ -ne 'config.json' -and $before.Files.ContainsKey($_) -and $before.Files[$_] -ne $after.Files[$_] })
    foreach ($rel in $pinnedFiles) {
        if ($before.Hashes[$rel] -ne $after.Hashes[$rel] -and $changed -notcontains $rel) { $changed += $rel }
    }
    if ($added.Count -gt 0 -or $removed.Count -gt 0 -or $changed.Count -gt 0) {
        throw "Application folder mutated during clean boot/probes: added=$($added -join ','); removed=$($removed -join ','); changed=$($changed -join ',')"
    }
    $bytecode = @(Get-ChildItem -LiteralPath $appDir -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -eq '__pycache__' -or $_.Extension -eq '.pyc' })
    if ($bytecode.Count -gt 0) {
        throw "Bytecode written into application folder: $($bytecode[0].FullName)"
    }
    Write-Host "  [ok] Relocated boot, offline BookNLP handshake, FFmpeg libopus, zero app-folder writes ($($after.Files.Count) files unchanged)"

    # ---- Phase B: Second-copy single-instance refusal ----
    New-Item -ItemType Junction -Path $app2Dir -Target $appDir | Out-Null
    $holder = Start-GhostApp -DesktopName $desktopName -LaunchDir $appDir -WorkingDir $cwd -Tag 'second-copy-first'
    try {
        $holderWindows = Wait-AppWindow -DesktopHandle $desktopHandle -App $holder -TimeoutSeconds 30
        $lockDeadline = [DateTime]::UtcNow.AddSeconds(15)
        while (-not (Test-DataLockHeld $dataRoot) -and [DateTime]::UtcNow -lt $lockDeadline) {
            Start-Sleep -Milliseconds 150
        }
        if (-not (Test-DataLockHeld $dataRoot)) {
            throw "First copy did not acquire data lock under '$dataRoot'."
        }

        $second = Start-GhostApp -DesktopName $desktopName -LaunchDir $app2Dir -WorkingDir $cwd -Tag 'second-copy-second'
        try {
            $dialogWindows = Wait-AppWindow -DesktopHandle $desktopHandle -App $second -TimeoutSeconds 30
            foreach ($hwnd in $dialogWindows) { [void][StoneTextSmoke.Launcher]::PostClose($hwnd) }
            $secondExit = Wait-AppExit -App $second -TimeoutSeconds 20
            $secondErr = Read-LogText $second.StderrFile
            if ($secondExit -ne 1) {
                throw "Second copy expected exit 1, got $secondExit. stderr: $secondErr"
            }
            if ($secondErr -notmatch 'already running') {
                throw "Second copy stderr did not report already-running refusal: '$secondErr'"
            }
            if ($null -ne [StoneTextSmoke.Launcher]::ExitCode($holder.Handle)) {
                throw 'First copy exited unexpectedly while second copy was refused.'
            }
        } finally {
            Stop-GhostApp $second
        }

        foreach ($hwnd in $holderWindows) { [void][StoneTextSmoke.Launcher]::PostClose($hwnd) }
        $holderExit = Wait-AppExit -App $holder -TimeoutSeconds 20
        if ($holderExit -ne 0) {
            throw "First copy expected clean exit 0, got $holderExit."
        }
    } finally {
        Stop-GhostApp $holder
        if (Test-Path -LiteralPath $app2Dir) { [System.IO.Directory]::Delete($app2Dir) }
    }
    Write-Host '  [ok] Second-copy refusal (exit 1, first copy stayed alive and exited 0)'

    # ---- Phase C: Invalid config refusal ----
    Write-BootConfig -TargetAppDir $appDir -TargetDataRoot 'relative-data'
    $bad = Start-GhostApp -DesktopName $desktopName -LaunchDir $appDir -WorkingDir $cwd -Tag 'config-failure'
    try {
        $badWindows = Wait-AppWindow -DesktopHandle $desktopHandle -App $bad -TimeoutSeconds 30
        foreach ($hwnd in $badWindows) { [void][StoneTextSmoke.Launcher]::PostClose($hwnd) }
        $badExit = Wait-AppExit -App $bad -TimeoutSeconds 20
        $badErr = Read-LogText $bad.StderrFile
        if ($badExit -ne 1) {
            throw "Invalid config expected exit 1, got $badExit. stderr: $badErr"
        }
        if ([string]::IsNullOrWhiteSpace($badErr)) {
            throw 'Invalid config wrote no error text to stderr.'
        }
        if ((Test-Path -LiteralPath (Join-Path $cwd 'relative-data')) -or (Test-Path -LiteralPath (Join-Path $appDir 'relative-data'))) {
            throw 'Invalid config created a relative-data folder.'
        }
    } finally {
        Stop-GhostApp $bad
    }
    Write-Host "  [ok] Invalid-config refusal (exit 1, stderr: $badErr)"
} finally {
    [StoneTextSmoke.Launcher]::CloseDesktopHandle($desktopHandle)
}
