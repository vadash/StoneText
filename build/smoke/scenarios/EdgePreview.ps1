<#
.SYNOPSIS
    EdgePreview (opt-in): verifies live Edge TTS catalog fetch and synthesis through the
    bundled Edge worker over stdio JSON, asserting non-empty MP3 output.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] $Context
)

$ErrorActionPreference = 'Stop'

$outDir = Join-Path $Context.SmokeRoot 'edge-preview'
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$pythonExe = Join-Path $Context.PublishDir 'runtime/edge/python.exe'
$workerScript = Join-Path $Context.PublishDir 'workers/edge/worker.py'
foreach ($required in @($pythonExe, $workerScript)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "publish output is missing Edge asset '$required'; run build/Invoke-Assemble.ps1 first"
    }
}

$mp3Path = Join-Path $outDir 'edge-preview.mp3'
$previewSentence = 'The quick brown fox jumps over the lazy dog.'

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $pythonExe
$psi.ArgumentList.Add('-B')
$psi.ArgumentList.Add('-I')
$psi.ArgumentList.Add('-X')
$psi.ArgumentList.Add('utf8')
$psi.ArgumentList.Add($workerScript)
$psi.WorkingDirectory = $Context.PublishDir
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true

$proc = [System.Diagnostics.Process]::Start($psi)
$job = [StoneText.Build.TreeJob]::CreateKillOnClose()
try {
    [StoneText.Build.TreeJob]::Assign($job, $proc.Handle)
    $stderrTask = $proc.StandardError.ReadToEndAsync()

    function Read-WorkerMessage {
        param([int]$TimeoutMs = 60000)
        $task = $proc.StandardOutput.ReadLineAsync()
        if (-not $task.Wait($TimeoutMs)) {
            [StoneText.Build.TreeJob]::Terminate($job)
            throw "Edge worker timed out waiting for protocol event (${TimeoutMs}ms)."
        }
        $line = $task.Result
        if ($null -eq $line) {
            throw "Edge worker closed stdout unexpectedly. stderr: $($stderrTask.GetAwaiter().GetResult())"
        }
        return ($line | ConvertFrom-Json)
    }

    $started = Read-WorkerMessage -TimeoutMs 30000
    if ([int]$started.protocol -ne 1 -or [string]$started.event -ne 'started') {
        throw "Unexpected Edge worker handshake: $($started | ConvertTo-Json -Compress)"
    }

    $catReq = @{ protocol = 1; id = 'edge-cat-1'; op = 'catalog' } | ConvertTo-Json -Compress
    $proc.StandardInput.WriteLine($catReq)
    $proc.StandardInput.Flush()

    $catResp = Read-WorkerMessage -TimeoutMs 60000
    if ([string]$catResp.event -eq 'error') {
        throw "Live Edge catalog failed ($($catResp.category)): $($catResp.message)"
    }
    if ([string]$catResp.event -ne 'done' -or [string]$catResp.id -ne 'edge-cat-1') {
        throw "Unexpected Edge catalog response: $($catResp | ConvertTo-Json -Compress)"
    }
    $voices = @($catResp.voices)
    if ($voices.Count -eq 0) { throw 'Live Edge catalog returned 0 voices.' }
    $sourceRevision = [string]$catResp.source_revision

    $chosen = @($voices | Where-Object { $_.ShortName -eq 'en-US-AriaNeural' }) | Select-Object -First 1
    if (-not $chosen) {
        $chosen = @($voices | Where-Object { [string]$_.ShortName -like 'en-*' }) | Select-Object -First 1
    }
    if (-not $chosen) { $chosen = $voices[0] }
    $voiceName = [string]$chosen.ShortName

    $synReq = @{
        protocol = 1
        id       = 'edge-syn-1'
        op       = 'synthesize'
        voice    = $voiceName
        text     = $previewSentence
        dest     = $mp3Path
    } | ConvertTo-Json -Compress
    $proc.StandardInput.WriteLine($synReq)
    $proc.StandardInput.Flush()

    $synResp = Read-WorkerMessage -TimeoutMs 60000
    if ([string]$synResp.event -eq 'error') {
        throw "Live Edge synthesis failed ($($synResp.category)): $($synResp.message)"
    }
    if ([string]$synResp.event -ne 'done' -or [string]$synResp.id -ne 'edge-syn-1') {
        throw "Unexpected Edge synthesis response: $($synResp | ConvertTo-Json -Compress)"
    }
    if ([double]$synResp.duration_seconds -le 0.0 -or [int]$synResp.audio_bytes -le 0) {
        throw "Edge synthesis returned empty audio metrics: $($synResp | ConvertTo-Json -Compress)"
    }

    $proc.StandardInput.Close()
    if (-not $proc.WaitForExit(15000)) {
        [StoneText.Build.TreeJob]::Terminate($job)
        throw 'Edge worker did not exit cleanly within 15s after stdin EOF.'
    }
    if ($proc.ExitCode -ne 0) {
        throw "Edge worker exited with $($proc.ExitCode). stderr: $($stderrTask.GetAwaiter().GetResult())"
    }
} finally {
    [StoneText.Build.TreeJob]::Close($job)
    $proc.Dispose()
}

if (-not (Test-Path -LiteralPath $mp3Path -PathType Leaf)) {
    throw "Edge synthesis produced no MP3 file at '$mp3Path'."
}
$mp3Bytes = (Get-Item -LiteralPath $mp3Path).Length
$duration = Get-SmokeAudioDuration -BundleDir $Context.PublishDir -AudioPath $mp3Path -TempDir $outDir

Write-Host ("  [ok] Live Edge ({0}): {1} voices; synthesized '{2}' -> {3} bytes ({4:N2}s MP3)" -f
    $sourceRevision, $voices.Count, $voiceName, $mp3Bytes, $duration)
