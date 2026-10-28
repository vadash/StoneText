<#
.SYNOPSIS
    Worker-side fixture control: the mode file the staged dispatcher reads per one-shot
    worker spawn, the catalog-request log that proves a refresh was served, and the edge
    catalog probe that speaks the worker's JSON-lines protocol through the same staged
    interpreter and worker script the launched app uses.
#>

# The control file the staged dispatcher reads per one-shot worker spawn: the
# outage path flips it mid-session, product code untouched.
function Set-FixtureMode {
    param([string]$Mode, [string]$StepName)
    Set-Content -Path $job.WorkerModeFile -Value $Mode -Encoding Ascii
    Add-EvidenceStep -Steps $steps -Step (@{ step = $StepName; mode = $Mode })
}

# The fixture worker appends one line per served catalog request beside the mode file, and
# only to a file that already exists, so the app and the worker's own tests see today's
# behavior untouched. The refresh steps create the file themselves; that is what turns a
# read which changes nothing on screen into something observable.
function Get-FixtureCatalogLogPath {
    return (Join-Path (Split-Path -Parent $job.WorkerModeFile) 'smoke-catalog-log.txt')
}

# Truncated before each refresh click so the wait looks for a line from THIS read; a request
# the fixture served for an earlier click would otherwise satisfy it.
function Reset-FixtureCatalogLog {
    $path = Get-FixtureCatalogLogPath
    Set-Content -Path $path -Value '' -Encoding Ascii -NoNewline
    return $path
}

# Every complete line the fixture worker appended, oldest first. An unterminated tail is a
# write still in flight, so it is dropped rather than parsed as a truncated outcome.
function Read-FixtureCatalogLog {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    try {
        $raw = Get-Content -LiteralPath $Path -Raw -Encoding Ascii
    } catch [System.IO.IOException] {
        return @()
    }
    if ([string]::IsNullOrEmpty($raw)) { return @() }
    $complete = $raw
    if (-not $complete.EndsWith("`n")) {
        $lastBreak = $complete.LastIndexOf("`n")
        $complete = if ($lastBreak -ge 0) { $complete.Substring(0, $lastBreak) } else { '' }
    }
    return @($complete -split "`r?`n" |
            Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { $_.Trim() })
}

# A catalog read that fails while a catalog is already held leaves the screen identical to no
# read at all, and the refresh button's disabled window is narrower than one probe over the
# picker rows, so the button could never prove the read happened. The fixture worker's own
# log can: one line naming the mode and what the request produced. Returns the observation
# the step records; a dialog while the refresh runs is a failure, not an observation.
function Wait-CastingRefreshObserved {
    param([IntPtr]$MainHwnd, [string]$ExpectedMode, [int]$Seconds = 30, [int]$FinishSeconds = 60)
    $logPath = Get-FixtureCatalogLogPath
    $outcome = Wait-UiaCondition -Driver $driver -PollMilliseconds 100 -TimeoutSeconds $Seconds -Optional `
        -Description "the fixture worker to serve a $ExpectedMode catalog request" `
        -Probe {
        foreach ($line in @(Read-FixtureCatalogLog -Path $logPath)) {
            $parts = $line -split ' ', 2
            if ($parts.Count -eq 2 -and $parts[0] -eq $ExpectedMode) { return ([string]$parts[1]) }
        }
        return $null
    } -StateOf {
        param($value)
        'the catalog log recorded no request for the expected mode'
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected failure dialog during a catalog refresh: ' + ($failureLines -join ' | ')) }
    }
    if ($null -eq $outcome) {
        return @{ refreshRan = $false; outcome = ''; requests = @(Read-FixtureCatalogLog -Path $logPath) }
    }
    # The line proves the read started; the button reports when the refresh finished, so the
    # state the step reads next is the settled state rather than a mid-refresh one. A button
    # that never re-enables is a refresh that never finished, which is its own failure and not
    # the "no read was served" the caller records, so this wait throws instead of reporting.
    Wait-UiaCondition -Driver $driver -PollMilliseconds 100 -TimeoutSeconds $FinishSeconds `
        -Description 'the running refresh to finish' `
        -Probe {
        $button = Find-ElementById $MainHwnd 'CastingRefreshButton'
        if ($null -eq $button) { return $null }
        return ([bool]$button.Current.IsEnabled)
    } -StateOf {
        param($value)
        'the refresh button stayed disabled'
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected failure dialog during a catalog refresh: ' + ($failureLines -join ' | ')) }
    }
    $failureLines = Read-AppDialogLines
    if ($null -ne $failureLines) { throw ('unexpected failure dialog during a catalog refresh: ' + ($failureLines -join ' | ')) }
    return @{
        refreshRan = $true
        outcome    = [string]$outcome
        requests   = @(Read-FixtureCatalogLog -Path $logPath)
    }
}

# The catalog as the real one-shot worker serves it: the request line goes over the same
# JSON-lines stdin/stdout protocol the application speaks, to the same staged interpreter
# and worker script the launched app uses.
function Invoke-EdgeCatalogProbe {
    param([string]$AppDir, [int]$Seconds = 180)
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = (Join-Path $AppDir 'runtime/edge/python.exe')
    # -B: -I implies -E, so PYTHONDONTWRITEBYTECODE does not reach this child. The probe must
    # not write bytecode into the app copy it is observing (manifest purity would fail it).
    $startInfo.Arguments = '-B -I -X utf8 "workers\edge\worker.py"'
    $startInfo.WorkingDirectory = $AppDir
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $probeProcess = [System.Diagnostics.Process]::Start($startInfo)
    try {
        # One aggregate wall deadline for the whole protocol pump; the driver owns the
        # arithmetic, and each blocking read is bounded by what remains of it.
        $probeDeadline = Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds $Seconds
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
            $message = $line | ConvertFrom-Json
            if ($message.event -eq 'done') {
                $voices = @($message.voices)
                $available = @($voices | Where-Object { ($null -eq $_.Status) -or ($_.Status -eq 'GA') } | ForEach-Object { [string]$_.ShortName })
                return [ordered]@{
                    voiceCount          = $voices.Count
                    availableCount      = $available.Count
                    availableShortNames = $available
                    sourceRevision      = [string]$message.source_revision
                }
            }
            if ($message.event -eq 'error') { throw "edge catalog probe failed: $($message.category): $($message.message)" }
        }
    } finally {
        try {
            $probeProcess.StandardInput.Close()
            if (-not $probeProcess.WaitForExit(15000)) { $probeProcess.Kill() }
        } catch {
            Write-Verbose "probe shutdown cleanup only: $($_.Exception.Message)"
        }
        $probeProcess.Dispose()
    }
}
