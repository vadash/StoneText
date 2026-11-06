<#
.SYNOPSIS
    The check script: fast-verifies the staged release and owns clear-scratch-but-cache.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's two work roots before any child runs, and gives this entry point its own temp
    directory. Every child starts through build/core/ProcessRunner.ps1 with a finite wall-clock
    deadline and kill-on-close job ownership: expiry terminates the whole process tree and is a
    named failure. Run this script from a background or hidden CLI so nothing steals focus.

    The verify is one size-plus-mtime pass over the release inside a fixed wall-clock budget:
    Assert-BundleManifest collects one disk enumeration plus the mtime sidecar, passes with zero
    hashes on a full match, and hashes only new, size-changed, or mtime-changed paths. A step that
    cannot start with at least one second left fails as CHECK EXPIRED; there is no unbounded form.

    -Clear clears the scratch root (and the disposable portable root) with the guarded robocopy
    pass, keeps the cache, and runs nothing else.
.PARAMETER BudgetSeconds
    The whole-run wall-clock budget in seconds. Defaults to 120; the range is fixed at 1..120.

.PARAMETER Clear
    Clear the scratch root (and the portable root), keep the cache, and run nothing else.

.PARAMETER Force
    With -Clear, also clear the cache root after printing the re-download cost.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Check.ps1

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Check.ps1 -Clear

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Check.ps1 -Clear -Force
#>
[CmdletBinding()]
param(
    # The whole-run wall-clock budget; the verify gets only what remains of it.
    [ValidateRange(1, 120)]
    [int]$BudgetSeconds = 120,

    # Clear the scratch root (and the portable root), keep the cache, and run nothing else.
    [switch]$Clear,

    # With -Clear, also clear the cache root after printing the re-download cost.
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

if ($Force -and -not $Clear) {
    throw '-Force needs -Clear: it confirms the cache clear named by -Clear.'
}

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'bundle/BundleManifest.ps1')

$paths = Initialize-BuildHarness -EntryPoint 'check'

if ($Clear) {
    Clear-BuildScratch -IncludeCache:$Force -Force:$Force
    exit 0
}

$start = [DateTime]::UtcNow
$end = $start.AddSeconds($BudgetSeconds)

$left = [int][Math]::Floor(($end - [DateTime]::UtcNow).TotalSeconds)
if ($left -lt 1) {
    throw ("CHECK EXPIRED: the {0} s wall-clock budget was gone before the verify; the check reports no result." -f $BudgetSeconds)
}

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$release = Join-Path $paths.Repo $manifest.output
$bundleManifestPath = Join-Path $release 'bundle-manifest.json'
if (-not (Test-Path -LiteralPath $bundleManifestPath -PathType Leaf)) {
    throw ("No verified release at {0} (bundle-manifest.json is missing). Ship builds it; check only verifies." -f $release)
}
Invoke-Step 'fast-verify' {
    $record = Assert-BundleManifest -Release $release -ManifestPath $bundleManifestPath
    Write-Host ('check passed: {0} files, {1} bytes.' -f $record.bundle.total_files, $record.bundle.total_bytes)
}

Write-Host ("Check passed in {0:N1} s of {1} s." -f ([DateTime]::UtcNow - $start).TotalSeconds, $BudgetSeconds)
