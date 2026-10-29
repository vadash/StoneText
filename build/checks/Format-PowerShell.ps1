<#
.SYNOPSIS
    Formats every tracked PowerShell file with the pinned PSScriptAnalyzer.

.DESCRIPTION
    Loads build/BuildHarness.ps1 so the pinned module resolves from .work/cache/vendor/pssa and
    every download, temp, and home stays inside the work root, then rewrites each tracked
    .ps1/.psm1/.psd1 whose layout differs from build/checks/PSScriptAnalyzerSettings.psd1. Files whose
    content does not change are not rewritten, so their timestamps stay as they were.

    Run it from a background console; it downloads the pinned module on first use and never
    installs anything machine-wide.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/checks/Format-PowerShell.ps1
#>
[CmdletBinding()]
param(
    # Report what would change without writing. The gate uses this shape. The pre-commit hook
    # writes, because a commit that lands unformatted is the defect the hook exists to stop.
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '../BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'Pssa.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'format'

$module = Install-PssaModule -ManifestPath (Join-Path $PSScriptRoot '../pssa-manifest.json') `
    -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
Import-PssaModule -ModulePath $module | Out-Null
$settings = Join-Path $PSScriptRoot 'PSScriptAnalyzerSettings.psd1'

if ($Check) {
    Assert-PowerShellFormat -Repo $paths.Repo -Settings $settings
    Write-Host 'PowerShell format: clean.'
    return
}

$rewritten = Format-PowerShellSource -Repo $paths.Repo -Settings $settings
Write-Host ("PowerShell format: {0} file(s) rewritten." -f $rewritten.Count)
