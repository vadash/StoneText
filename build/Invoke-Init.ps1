<#
.SYNOPSIS
    The init script: downloads pins and seeds the cache on empty .work.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's two work roots before any child runs, and gives this entry point its own temp
    directory. Every child starts through build/core/ProcessRunner.ps1 with a finite wall-clock
    deadline and kill-on-close job ownership: expiry terminates the whole process tree and is a
    named failure. Run this script from a background or hidden CLI so nothing steals focus.

    This owns what build/Invoke-Build.ps1's download section does: the pinned FFmpeg tools, the
    pinned PSScriptAnalyzer module, the pinned Phonon bundle, and the worker bundle's pinned
    packages. It restores and builds nothing; the ship lane owns the application build.
    Nothing here downloads at product run time.
#>
[CmdletBinding()]
param(
    # Re-derives the committed worker manifest and nothing else.
    [switch]$WorkerManifest,

    # Re-resolves the worker package sets even when the vendor trees satisfy their pins.
    [switch]$ForceResolve
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerRuntimeRail.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'checks/Pssa.ps1')

$paths = Initialize-BuildHarness -EntryPoint 'init'
$repo = $paths.Repo

if ($WorkerManifest) {
    Install-WorkerBundle -Repo $repo -Paths $paths -ForceResolve:$ForceResolve
    exit 0
}

# --- Pinned tooling: one downloader, one cache root. ---
Invoke-Step 'install-ffmpeg' {
    Install-FfmpegTools -ManifestPath (Join-Path $PSScriptRoot 'ffmpeg-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
} | Out-Null
Invoke-Step 'install-pssa' {
    Install-PssaModule -ManifestPath (Join-Path $PSScriptRoot 'pssa-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
} | Out-Null
Invoke-Step 'worker-bundle' {
    Install-WorkerBundle -Repo $repo -Paths $paths -ForceResolve:$ForceResolve
}
Invoke-Step 'install-phonon' {
    Install-PhononBundle -ManifestPath (Join-Path $PSScriptRoot 'phonon-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
} | Out-Null

Write-Host 'Init ready: pins downloaded, cache seeded.'
