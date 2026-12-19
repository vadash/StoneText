<#
.SYNOPSIS
    Runs StoneText packaging and hardware smoke probes against a published portable bundle.

.DESCRIPTION
    Smoke owns only what C# tests cannot prove: the published self-contained portable bundle
    booting cleanly on an isolated desktop and talking to real OS, native, and hardware runtimes.
    Each probe is a plain pass/fail script under build/smoke/scenarios/; the runner exits non-zero
    on the first failure or if any launched smoke process owns the user's foreground window.

.PARAMETER Scenario
    Probe name from the catalog, or All (the default) for every non-opt-in probe.

.PARAMETER ListScenarios
    Prints available probe names, opt-in status, and descriptions, then exits 0.

.PARAMETER PublishDir
    Portable bundle folder; defaults to .work/portable/StoneText-win-x64.

.PARAMETER SmokeRoot
    Scratch root for smoke runs; defaults to .work/scratch/smoke.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario BundleBoot
#>
[CmdletBinding()]
param(
    [string]$Scenario = 'All',
    [switch]$ListScenarios,
    [string]$PublishDir,
    [string]$SmokeRoot
)

$ErrorActionPreference = 'Stop'

$script:SmokeCatalog = @(
    [pscustomobject]@{
        Name        = 'BundleBoot'
        OptIn       = $false
        Description = 'Relocated non-ASCII bundle boot, DOTNET_ROOT isolation, zero app-folder writes, offline worker + FFmpeg probes, second-copy refusal, and invalid-config refusal.'
    }
    [pscustomobject]@{
        Name        = 'CudaSynthesis'
        OptIn       = $true
        Description = 'Opt-in Ampere+ GPU probe: runs bundled CUDA Phonon (ptts.exe) directly and verifies GPU telemetry and non-empty WAV output.'
    }
    [pscustomobject]@{
        Name        = 'OmniVoiceSynthesis'
        OptIn       = $true
        Description = 'Opt-in CUDA GPU probe: runs bundled OmniVoice worker (--synth-check) directly and verifies GPU telemetry and non-empty WAV output.'
    }
    [pscustomobject]@{
        Name        = 'EdgePreview'
        OptIn       = $true
        Description = 'Opt-in live-service probe: runs bundled Edge worker over stdio JSON for live catalog fetch and synthesis of the fixed preview sentence.'
    }
)

if ($ListScenarios) {
    foreach ($entry in $script:SmokeCatalog) {
        $tag = if ($entry.OptIn) { '[opt-in]' } else { '[default]' }
        Write-Host ("{0,-20} {1,-10} {2}" -f $entry.Name, $tag, $entry.Description)
    }
    exit 0
}

$validNames = @('All') + @($script:SmokeCatalog | ForEach-Object { $_.Name })
if ($Scenario -eq 'All') {
    $selected = @($script:SmokeCatalog | Where-Object { -not $_.OptIn })
} else {
    $match = @($script:SmokeCatalog | Where-Object { $_.Name -ceq $Scenario })
    if ($match.Count -eq 0) {
        throw "Unknown smoke scenario '$Scenario'. Valid scenarios: $($validNames -join ', ')."
    }
    $selected = $match
}

. (Join-Path (Split-Path -Parent $PSScriptRoot) 'BuildKit.ps1')
$paths = Initialize-BuildEnv -EntryPoint 'smoke'
if (-not $PublishDir) {
    $PublishDir = Join-Path $paths.Portable $script:BuildPortableFolder
}
if (-not $SmokeRoot) {
    $SmokeRoot = Join-Path $paths.Scratch 'smoke'
}
if (-not (Test-Path -LiteralPath (Join-Path $PublishDir 'StoneText.exe') -PathType Leaf)) {
    throw "Publish output not found: $PublishDir"
}

. (Join-Path $PSScriptRoot 'SmokeInterop.ps1')

New-Item -ItemType Directory -Force -Path $SmokeRoot | Out-Null

# Shared direct-probe helpers used by hardware/live scenarios.
function Get-SmokeGpuInfo {
    param([string]$TempDir)
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $stdoutFile = Join-Path $TempDir 'nvidia-smi.out'
    $stderrFile = Join-Path $TempDir 'nvidia-smi.err'
    try {
        $probe = Invoke-TreeProcess -FilePath 'nvidia-smi.exe' `
            -ArgumentList @('--query-gpu=name,driver_version,compute_cap', '--format=csv,noheader') `
            -DeadlineSeconds 30 -StdoutFile $stdoutFile -StderrFile $stderrFile
    } catch {
        throw "nvidia-smi.exe could not be started (CUDA GPU/driver prerequisite missing): $($_.Exception.Message)"
    }
    if ($probe.ExitCode -ne 0) {
        throw "nvidia-smi.exe failed (exit $($probe.ExitCode)): $($probe.StdErr.Trim())"
    }
    $line = @(([string]$probe.StdOut) -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) |
        Select-Object -First 1
    if (-not $line) { throw 'nvidia-smi.exe returned no GPU rows.' }
    $fields = @($line -split ',' | ForEach-Object { $_.Trim() })
    if ($fields.Count -lt 3) { throw "Unexpected nvidia-smi output: '$line'" }
    return [pscustomobject]@{
        Name              = [string]$fields[0]
        DriverVersion     = [string]$fields[1]
        Capability        = [string]$fields[2]
        CapabilityVersion = [version]$fields[2]
    }
}

function Get-SmokeAudioDuration {
    param(
        [Parameter(Mandatory)] [string]$BundleDir,
        [Parameter(Mandatory)] [string]$AudioPath,
        [Parameter(Mandatory)] [string]$TempDir
    )
    $ffprobe = Join-Path $BundleDir 'runtime/ffmpeg/ffprobe.exe'
    if (-not (Test-Path -LiteralPath $ffprobe -PathType Leaf)) {
        throw "publish output has no runtime/ffmpeg/ffprobe.exe; run build/Invoke-Assemble.ps1 first"
    }
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $result = Invoke-TreeProcess -FilePath $ffprobe `
        -ArgumentList @('-v', 'error', '-show_entries', 'format=duration', '-of', 'default=noprint_wrappers=1:nokey=1', $AudioPath) `
        -DeadlineSeconds 30 `
        -StdoutFile (Join-Path $TempDir 'ffprobe.out') `
        -StderrFile (Join-Path $TempDir 'ffprobe.err')
    if ($result.ExitCode -ne 0) {
        throw "ffprobe failed on '$AudioPath' (exit $($result.ExitCode)): $($result.StdErr.Trim())"
    }
    $duration = 0.0
    if (-not [double]::TryParse(($result.StdOut.Trim()), [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$duration)) {
        throw "ffprobe returned non-numeric duration '$($result.StdOut.Trim())' for '$AudioPath'"
    }
    if ($duration -le 0.0) {
        throw "ffprobe reported non-positive duration ($duration s) for '$AudioPath'"
    }
    return $duration
}

# Snapshot shipping config.json as a belt-and-braces guard so no probe can ever leave dirt in PublishDir.
$portableConfigPath = Join-Path $PublishDir 'config.json'
$portableConfigExisted = Test-Path -LiteralPath $portableConfigPath -PathType Leaf
$portableConfigBackup = if ($portableConfigExisted) { [System.IO.File]::ReadAllBytes($portableConfigPath) } else { $null }

# Poison .NET host resolution so launched executables must boot purely from their self-contained bundle.
$savedDotnet = @{
    DOTNET_ROOT              = $env:DOTNET_ROOT
    DOTNET_ROOT_X86          = $env:DOTNET_ROOT_X86
    DOTNET_MULTILEVEL_LOOKUP = $env:DOTNET_MULTILEVEL_LOOKUP
}
$env:DOTNET_ROOT = 'C:\nonexistent-stonetext-runtime'
$env:DOTNET_ROOT_X86 = 'C:\nonexistent-stonetext-runtime'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'

$context = [pscustomobject]@{
    Repo         = $paths.Repo
    PublishDir   = $PublishDir
    SmokeRoot    = $SmokeRoot
    TempDir      = $paths.Temp
    LaunchedPids = (New-Object System.Collections.Generic.List[int])
}

try {
    foreach ($entry in $selected) {
        $scriptPath = Join-Path (Join-Path $PSScriptRoot 'scenarios') "$($entry.Name).ps1"
        if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
            throw "Smoke scenario script missing: $scriptPath"
        }
        Write-Host "==> Running smoke scenario: $($entry.Name)"
        & { param($p, $c) . $p -Context $c } $scriptPath $context
        Write-Host "<== PASS: $($entry.Name)"
    }

    $foregroundAfter = [StoneTextSmoke.Launcher]::GetForegroundWindow()
    $foregroundPid = [uint32]0
    [void][StoneTextSmoke.Launcher]::GetWindowThreadProcessId($foregroundAfter, [ref]$foregroundPid)
    $focusPreserved = ($context.LaunchedPids -notcontains [int]$foregroundPid)
    Write-Host "Focus preserved: $focusPreserved"
    if (-not $focusPreserved) {
        throw "Smoke process PID $foregroundPid owns the user's foreground window."
    }
    Write-Host 'All selected smoke scenarios passed.'
} finally {
    foreach ($key in $savedDotnet.Keys) {
        if ($null -eq $savedDotnet[$key]) {
            Remove-Item -Path "env:$key" -ErrorAction SilentlyContinue
        } else {
            Set-Item -Path "env:$key" -Value $savedDotnet[$key]
        }
    }
    if ($portableConfigExisted) {
        [System.IO.File]::WriteAllBytes($portableConfigPath, $portableConfigBackup)
    }
}
