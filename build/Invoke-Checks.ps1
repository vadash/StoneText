<#
.SYNOPSIS
    Contained build/check/publish runner for StoneText.

.DESCRIPTION
    Every tool child runs with its caches, temp, and home redirected into the repository's
    disposable .work root, set BEFORE any tool runs. Run this script from a background or hidden
    CLI so nothing ever steals focus from the user's active window.

    Modes:
      Verify  - restore, build, format verification, full regression suite (default)
      Publish - self-contained win-x64 folder publish into .work/release/StoneText-win-x64

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify
#>
[CmdletBinding()]
param(
    [ValidateSet('Verify', 'Publish')]
    [string]$Mode = 'Verify'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo '.work'

# --- Containment: every tool environment variable is set before the first child runs. ---
$temp = Join-Path $work 'tmp'
$nuget = Join-Path $work 'nuget'
$env:TEMP = $temp
$env:TMP = $temp
$env:DOTNET_CLI_HOME = Join-Path $work 'dotnet-home'
$env:NUGET_PACKAGES = $nuget
$env:NUGET_HTTP_CACHE_PATH = Join-Path $work 'nuget-http'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
foreach ($directory in @($temp, $nuget, (Join-Path $work 'dotnet-home'), (Join-Path $work 'checks'))) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$solution = Join-Path $repo 'StoneText.slnx'

function Invoke-Step {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "==> $Name"
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Name' failed with exit code $LASTEXITCODE."
    }
}

$sdkActual = (& dotnet --version)
Write-Host "dotnet SDK: $sdkActual (pinned $($manifest.sdkVersion))"

if ($Mode -eq 'Publish') {
    if ($sdkActual -ne $manifest.sdkVersion) {
        throw "Pinned SDK $($manifest.sdkVersion) is required for Publish; found $sdkActual."
    }
    $release = Join-Path $repo $manifest.output
    Invoke-Step 'publish' {
        # A stale release folder must never masquerade as a fresh publish: wipe it first
        # (dotnet publish has no --no-incremental switch).
        if (Test-Path $release) { Remove-Item $release -Recurse -Force }
        & dotnet publish (Join-Path $repo 'src/StoneText.App') `
            -c $manifest.configuration `
            -r $manifest.runtimeIdentifier `
            --self-contained true `
            "-p:RuntimeFrameworkVersion=$($manifest.runtimeVersion)" `
            -o $release
    }
    $exe = Join-Path $release 'StoneText.exe'
    if (-not (Test-Path $exe)) {
        throw "Publish did not produce $exe."
    }
    Write-Host "Publish complete: $release"
    exit 0
}

Invoke-Step 'restore' { & dotnet restore $solution }
Invoke-Step 'build' { & dotnet build $solution -c Debug --no-restore }
Invoke-Step 'format' { & dotnet format $solution --verify-no-changes --no-restore }
Invoke-Step 'test' {
    & dotnet test $solution -c Debug --no-build `
        --logger "trx;LogFileName=results.trx" `
        --results-directory (Join-Path $work 'checks')
}
Write-Host "All checks passed. Results: $(Join-Path $work 'checks')"
