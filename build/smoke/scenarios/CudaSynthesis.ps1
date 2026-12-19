<#
.SYNOPSIS
    CudaSynthesis (opt-in): runs bundled CUDA Phonon (ptts.exe) directly on an Ampere+ GPU
    and asserts GPU telemetry and non-empty WAV output.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] $Context
)

$ErrorActionPreference = 'Stop'

$outDir = Join-Path $Context.SmokeRoot 'cuda-synthesis'
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$gpu = Get-SmokeGpuInfo -TempDir $outDir
if ($gpu.CapabilityVersion -lt [version]'8.0') {
    throw "CudaSynthesis requires Ampere+ GPU (compute capability >= 8.0); found $($gpu.Name) ($($gpu.Capability), driver $($gpu.DriverVersion))."
}

$cudaDir = Join-Path $Context.PublishDir 'runtime/phonon-cuda'
$pttsExe = Join-Path $cudaDir 'ptts.exe'
$modelDir = Join-Path $cudaDir 'model'
$weightsPath = Join-Path $modelDir 'model.safetensors'
$catalogPath = Join-Path $cudaDir 'voices.jsonl'

foreach ($required in @($pttsExe, $weightsPath, $catalogPath)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "publish output is missing CUDA Phonon asset '$required'; run build/Invoke-Assemble.ps1 first"
    }
}

$voiceId = ''
foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $row = $line | ConvertFrom-Json
    if (-not [string]::IsNullOrWhiteSpace([string]$row.voice_id)) {
        $voiceId = [string]$row.voice_id
        break
    }
}
if (-not $voiceId) { throw "No voice_id found in '$catalogPath'." }

$ver = Invoke-TreeProcess -FilePath $pttsExe -ArgumentList @('--version') `
    -WorkingDirectory $cudaDir -DeadlineSeconds 30 `
    -StdoutFile (Join-Path $outDir 'ptts-version.out') `
    -StderrFile (Join-Path $outDir 'ptts-version.err')
if ($ver.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($ver.StdOut)) {
    throw "ptts --version failed (exit $($ver.ExitCode)): $($ver.StdErr.Trim())"
}
$versionLine = ($ver.StdOut.Trim() -split "`r?`n")[0]

$wavPath = Join-Path $outDir 'cuda-check.wav'
$text = 'The quick brown fox jumps over the lazy dog.'
$synth = Invoke-TreeProcess -FilePath $pttsExe `
    -ArgumentList @(
        $text,
        '-m', $modelDir,
        '--voice-catalog', $cudaDir,
        '--lang', 'en',
        '--device', 'cuda',
        '-v', $voiceId,
        '--weights', 'model.safetensors',
        '--threads', '1',
        '-o', $wavPath
    ) `
    -WorkingDirectory $cudaDir -DeadlineSeconds 300 `
    -StdoutFile (Join-Path $outDir 'ptts-synth.out') `
    -StderrFile (Join-Path $outDir 'ptts-synth.err')
if ($synth.ExitCode -ne 0) {
    throw "CUDA ptts synthesis failed (exit $($synth.ExitCode)): $($synth.StdErr.Trim())"
}
if (-not (Test-Path -LiteralPath $wavPath -PathType Leaf)) {
    throw "CUDA ptts produced no WAV file at '$wavPath'."
}
$wavBytes = (Get-Item -LiteralPath $wavPath).Length
if ($wavBytes -le 44) {
    throw "CUDA ptts WAV output is empty ($wavBytes bytes): '$wavPath'."
}
$duration = Get-SmokeAudioDuration -BundleDir $Context.PublishDir -AudioPath $wavPath -TempDir $outDir

Write-Host ("  [ok] GPU: {0} (driver {1}, sm_{2}); {3}; voice {4}; WAV {5} bytes ({6:N2}s)" -f
    $gpu.Name, $gpu.DriverVersion, $gpu.Capability, $versionLine, $voiceId, $wavBytes, $duration)
