<#
.SYNOPSIS
    Harness-scope helpers shared by parent and worker modes: application launch and
    configuration, fixtures, containment, and staging.
#>

# The parts are listed through the one build loader. It is loaded on demand because a plain
# dot-source of this file may run before build/BuildKit.ps1 has loaded it.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/BuildParts.ps1')
}

# The build kit loads neither the evidence recorder nor the verdict seam, so the smoke lane
# loads its own two helpers before the fixtures define steps.
if (-not (Get-Command Add-EvidenceStep -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/EvidenceRecorder.ps1')
}
if (-not (Get-Command Invoke-ScenarioVerdict -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/Verdicts.ps1')
}
if (-not (Get-Command New-UiaDriver -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/UiaDriver.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'fixtures') -Name @(
            'AppLifecycle.ps1',
            'Books.ps1',
            'ConversionTree.ps1',
            'Probes.ps1',
            'WorkerFixtures.ps1',
            'Staging.ps1',
            'Report.ps1',
            'TreeState.ps1',
            'RelocationProbes.ps1'
        ))) { . $part }

# AppLifecycle.ps1     Read-Log, Test-LockHeld, Get-RuntimeIsolationEnvironment, Write-AppConfig,
#                      Start-StoneText, Stop-App, Wait-Exit
# Books.ps1            Get-FixtureBookDirectory, Get-FixtureBookCatalog, Install-FixtureBook
# ConversionTree.ps1   Get-ConversionTree, Read-ConversionStatus
# Probes.ps1           Get-VersionsProbeSource, Get-PolicyProbeSource, Invoke-RuntimeProbe
# WorkerFixtures.ps1   Install-FixtureEdgeWorker, Install-FixtureAnalysisWorker, Get-WorkerPythonPids
# Staging.ps1          New-SmokeStage
# Report.ps1           Invoke-SmokeReport
# TreeState.ps1        $script:RelocationPinnedFiles, Get-AppTreeState, Compare-AppTreeState,
#                      Get-AppBytecodePaths, Get-TempExecutableState, Compare-TempExecutableState
# RelocationProbes.ps1 $relocationProbeSource, Invoke-RelocationRuntimeProbe,
#                      Invoke-RelocationFfmpegProbe

# Smoke evidence only: fixtures compare a tree before and after a run, so a changed file is named
# by content. The build itself trusts markers and never hashes.
function Get-BuildSha256 {
    param([Parameter(Mandatory)] [string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

# Removed AutomationIds stay removed: resolving one fails the run by name instead of letting
# a deleted surface read again.
$script:SmokeRemovedAutomationIds = @('BottomStatusLine')

# The closed-world element check: every id the caller relies on resolves now with a named
# failure instead of a later null read, and every removed id stays absent. Callers pass only
# the ids visible on the page they stand on, because the tree shows the active screen alone.
function Assert-SmokeAutomationIds {
    param([IntPtr]$MainHwnd, [string[]]$Ids)
    $missing = @(@($Ids) | Where-Object { $null -eq (Find-ElementById $MainHwnd $_) })
    if ($missing.Count -gt 0) { throw "declared AutomationIds did not resolve: $($missing -join ', ')" }
    $leaked = @($script:SmokeRemovedAutomationIds | Where-Object { $null -ne (Find-ElementById $MainHwnd $_) })
    if ($leaked.Count -gt 0) { throw "removed AutomationIds still resolve: $($leaked -join ', ')" }
}
