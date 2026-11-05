<#
.SYNOPSIS
    Harness-scope helpers shared by parent and worker modes: application launch and
    configuration, fixtures, containment, and staging.
#>

# The parts are listed through the one build loader. It is loaded on demand because a plain
# dot-source of this file may run before build/BuildHarness.ps1 has loaded it.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/BuildParts.ps1')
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
