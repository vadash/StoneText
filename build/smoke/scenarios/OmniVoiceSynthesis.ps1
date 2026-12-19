<#
.SYNOPSIS
    OmniVoiceSynthesis (opt-in): runs bundled OmniVoice CUDA worker (--synth-check) directly
    and asserts GPU telemetry and non-empty WAV output.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] $Context
)

$ErrorActionPreference = 'Stop'

$outDir = Join-Path $Context.SmokeRoot 'omnivoice-synthesis'
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$gpu = Get-SmokeGpuInfo -TempDir $outDir

$pythonExe = Join-Path $Context.PublishDir 'runtime/omnivoice/python.exe'
$workerScript = Join-Path $Context.PublishDir 'workers/omnivoice/worker.py'
$catalogPath = Join-Path $Context.PublishDir 'workers/omnivoice/catalog.jsonl'
foreach ($required in @($pythonExe, $workerScript, $catalogPath)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "publish output is missing OmniVoice asset '$required'; run build/Invoke-Assemble.ps1 first"
    }
}

$design = ''
foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $row = $line | ConvertFrom-Json
    if (-not [string]::IsNullOrWhiteSpace([string]$row.design)) {
        $design = [string]$row.design
        break
    }
}
if (-not $design) { throw "No design string found in '$catalogPath'." }

$text = 'The harbor woke slowly, one lamp at a time, while the fishing boats eased out past the breakwater. ' +
    'Marta counted them from the kitchen window, as she had every morning for thirty years, ' +
    'and set the kettle on the stove before the first gull cried. ' +
    'By seven the quay was loud with nets and crates. She did not mind.'
$textPath = Join-Path $outDir 'synth-check-text.txt'
$wavPath = Join-Path $outDir 'synth-check.wav'
[System.IO.File]::WriteAllText($textPath, $text, (New-Object System.Text.UTF8Encoding($false)))

$savedEnv = @{}
foreach ($name in @('HF_HOME', 'HF_HUB_CACHE', 'HF_HUB_OFFLINE', 'TRANSFORMERS_OFFLINE')) {
    $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
}
[Environment]::SetEnvironmentVariable('HF_HOME', (Join-Path $Context.PublishDir 'models/huggingface'))
Remove-Item -Path 'env:HF_HUB_CACHE' -ErrorAction SilentlyContinue
[Environment]::SetEnvironmentVariable('HF_HUB_OFFLINE', '1')
[Environment]::SetEnvironmentVariable('TRANSFORMERS_OFFLINE', '1')

try {
    $check = Invoke-TreeProcess -FilePath $pythonExe `
        -ArgumentList @('-B', '-I', '-X', 'utf8', $workerScript, '--synth-check', '--instruct', $design, '--text-file', $textPath, '--out', $wavPath) `
        -WorkingDirectory $Context.PublishDir -DeadlineSeconds 300 `
        -StdoutFile (Join-Path $outDir 'omnivoice.out') `
        -StderrFile (Join-Path $outDir 'omnivoice.err')
} finally {
    foreach ($name in $savedEnv.Keys) {
        if ($null -eq $savedEnv[$name]) {
            Remove-Item -Path "env:$name" -ErrorAction SilentlyContinue
        } else {
            [Environment]::SetEnvironmentVariable($name, $savedEnv[$name])
        }
    }
}

if ($check.ExitCode -ne 0) {
    throw "OmniVoice --synth-check failed (exit $($check.ExitCode)): $($check.StdErr.Trim())"
}
$report = ($check.StdOut.Trim() -split "`r?`n" | Select-Object -Last 1) | ConvertFrom-Json
if (-not (Test-Path -LiteralPath $wavPath -PathType Leaf)) {
    throw "OmniVoice produced no WAV file at '$wavPath'."
}
$wavBytes = (Get-Item -LiteralPath $wavPath).Length
if ($wavBytes -le 44) {
    throw "OmniVoice WAV output is empty ($wavBytes bytes): '$wavPath'."
}
if ([double]$report.audio_seconds -le 0.0 -or [int]$report.sample_rate_hz -le 0) {
    throw "OmniVoice report has invalid audio metrics: $($check.StdOut.Trim())"
}
if ([string]::IsNullOrWhiteSpace([string]$report.device)) {
    throw "OmniVoice report omitted CUDA device telemetry: $($check.StdOut.Trim())"
}

Write-Host ("  [ok] GPU: {0} ({1}, cap {2}); torch {3}; peak VRAM {4:N2} GiB; WAV {5} bytes ({6:N2}s @ {7} Hz)" -f
    $report.device, $gpu.DriverVersion, $gpu.Capability, $report.torch, [double]$report.peak_vram_gib, $wavBytes, [double]$report.audio_seconds, [int]$report.sample_rate_hz)
