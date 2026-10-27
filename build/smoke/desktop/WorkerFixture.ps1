<#
.SYNOPSIS
    Worker-side fixture control: the mode file the staged dispatcher reads per one-shot
    worker spawn, and the edge catalog probe that speaks the worker's JSON-lines protocol
    through the same staged interpreter and worker script the launched app uses.
#>

# The control file the staged dispatcher reads per one-shot worker spawn: the
# outage path flips it mid-session, product code untouched.
function Set-FixtureMode {
    param([string]$Mode, [string]$StepName)
    Set-Content -Path $job.WorkerModeFile -Value $Mode -Encoding Ascii
    Add-EvidenceStep -Steps $steps -Step (@{ step = $StepName; mode = $Mode })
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
