<#
.SYNOPSIS
    ConversionRecovery: resume and discard of an interrupted conversion end to end.

.DESCRIPTION
    The record is the only thing here; the phase bodies live in
    build/smoke/flows/ConversionRecovery/, outside the registry's scenario directory, which
    holds exactly one file per record. Each phase dot-sources its own part before calling it:
    the registry runs this file with & (a child scope), so a function defined at this file's
    top level is gone by the time a phase runs — a scriptblock is not a closure over the scope
    it was created in, and command lookup then searches only the caller's chain. The part list
    is validated here, at load, so a missing or unlisted part fails the registry instead of a
    smoke run.
#>

# The one build loader is loaded on demand because this file is dot-sourced ahead of
# build/BuildHarness.ps1, which loads it in the smoke harness.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}
$null = Get-BuildPartPath -Directory (Join-Path (Split-Path -Parent $PSScriptRoot) 'flows/ConversionRecovery') `
    -Name @('Prepare.ps1', 'ParentFlow.ps1', 'WorkerFlow.ps1')

New-SmokeScenario -Name 'ConversionRecovery' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile', 'Phase',
    'IntactChunkIds', 'DamagedChunkIds', 'MissingChunkIds', 'ProtectedPaths') `
    -Description 'Interrupted conversion: launch offer, resume of validated and missing chunks, finalization of both metadata copies, protected discard, then a new import (minutes-scale analysis).' `
    -Prepare {
    param($smoke)
    . (Join-Path $PSScriptRoot '../flows/ConversionRecovery/Prepare.ps1')
    return (New-ConversionRecoveryFixture -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    . (Join-Path $PSScriptRoot '../flows/ConversionRecovery/ParentFlow.ps1')
    return (Invoke-ConversionRecoveryParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    . (Join-Path $PSScriptRoot '../flows/ConversionRecovery/WorkerFlow.ps1')
    Invoke-ConversionRecoveryWorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-ConversionRecoveryVerdict' -Sample 'ConversionRecovery.json' `
    -Mutation @{ Step = 'work-tree'; Field = 'abandonedTreePresent'; Value = $true; Criterion = 'work-tree.abandonedTreePresent' }
