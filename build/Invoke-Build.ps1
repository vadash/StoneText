<#
.SYNOPSIS
    The one downloader and builder: every pinned tool into .work/cache, then restore and build.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's two work roots before any child runs, and gives this entry point its own temp
    directory. Every child starts through build/core/ProcessRunner.ps1 with a finite wall-clock
    deadline and kill-on-close job ownership: expiry terminates the whole process tree and is a
    named failure. Run this script from a background or hidden CLI so nothing steals focus.

    Every transfer goes through build/core/Download.ps1, the one downloader: a cache hit is
    decided by size and hash, so a truncated entry heals instead of failing every later run.

    Modes:
      (default)        FFmpeg, PSScriptAnalyzer, the worker bundles, and Phonon into .work/cache,
                       then restore and build the solution
      -AppOnly         FFmpeg and PSScriptAnalyzer only, then restore and build; the release-only
                       bundles are skipped, which is what build/Invoke-Checks.ps1 needs
      -WorkerManifest  re-derive build/worker-manifest.json from its pins and exit

    Nothing here downloads at product run time.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Build.ps1

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Build.ps1 -WorkerManifest
#>
[CmdletBinding()]
param(
    # Stops after the tooling the application build and its tests need.
    [switch]$AppOnly,

    # Re-derives the committed worker manifest and nothing else.
    [switch]$WorkerManifest,

    # Re-resolves the worker package sets even when the vendor trees satisfy their pins.
    [switch]$ForceResolve,

    # Drops the cached worker vendor trees before resolving.
    [switch]$CleanVendor
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerRuntimeRail.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'checks/Pssa.ps1')

$paths = Initialize-BuildHarness -EntryPoint 'build'
$repo = $paths.Repo

if ($WorkerManifest) {
    Install-WorkerBundle -Repo $repo -Paths $paths -ForceResolve:$ForceResolve -CleanVendor:$CleanVendor
    exit 0
}

# --- Pinned tooling: one downloader, one cache root. ---
$ffmpegBin = Invoke-Step 'install-ffmpeg' {
    Install-FfmpegTools -ManifestPath (Join-Path $PSScriptRoot 'ffmpeg-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
}
Invoke-Step 'install-pssa' {
    Install-PssaModule -ManifestPath (Join-Path $PSScriptRoot 'pssa-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
} | Out-Null

if ($AppOnly) {
    # The deterministic process tests read the pinned interpreter out of the cache and the Edge
    # packages out of the staged bundle, so the gate stages the worker bundle too; Phonon is
    # release-only and stays out of a Verify run.
    Invoke-Step 'worker-bundle' { Install-WorkerBundle -Repo $repo -Paths $paths }
} else {
    Invoke-Step 'worker-bundle' {
        Install-WorkerBundle -Repo $repo -Paths $paths -ForceResolve:$ForceResolve -CleanVendor:$CleanVendor
    }
    Invoke-Step 'install-phonon' {
        Install-PhononBundle -ManifestPath (Join-Path $PSScriptRoot 'phonon-manifest.json') `
            -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
    } | Out-Null
}

# --- The application. ---
$solution = Join-Path $repo 'StoneText.slnx'
Invoke-ToolStep -Name 'restore' -FilePath 'dotnet' -ArgumentList @('restore', $solution) `
    -DeadlineSeconds 1800 -WorkingDirectory $repo | Out-Null
Invoke-ToolStep -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug', '--no-restore') `
    -DeadlineSeconds 1800 -WorkingDirectory $repo | Out-Null

Write-Host "Build ready. Pinned FFmpeg: $ffmpegBin"
