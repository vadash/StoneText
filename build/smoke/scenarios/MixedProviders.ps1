<#
.SYNOPSIS
    MixedProviders: one book cast across both speech providers, converted, exported, and observed.

.DESCRIPTION
    The record is the only thing here; the phase bodies live in
    build/smoke/flows/MixedProviders/, outside the registry's scenario directory, which holds
    exactly one file per record. Each phase dot-sources its own part before calling it: the
    registry runs this file with & (a child scope), so a function defined at this file's top
    level is gone by the time a phase runs. The part list is validated here, at load, so a
    missing or unlisted part fails the registry instead of a smoke run.
#>

# The one build loader is loaded on demand because this file is dot-sourced ahead of
# build/BuildHarness.ps1, which loads it in the smoke harness.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}
$null = Get-BuildPartPath -Directory (Join-Path (Split-Path -Parent $PSScriptRoot) 'flows/MixedProviders') `
    -Name @('Prepare.ps1', 'ParentFlow.ps1', 'WorkerFlow.ps1')

New-SmokeScenario -Name 'MixedProviders' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Mixed-provider cast and conversion: Edge plus Phonon chunks, exported parts'' own container probes, and the children''s scheduling observed (minutes-scale analysis).' `
    -Prepare {
    param($smoke)
    . (Join-Path $PSScriptRoot '../flows/MixedProviders/Prepare.ps1')
    return (Invoke-MixedProvidersPrepare -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    . (Join-Path $PSScriptRoot '../flows/MixedProviders/ParentFlow.ps1')
    return (Invoke-MixedProvidersParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    . (Join-Path $PSScriptRoot '../flows/MixedProviders/WorkerFlow.ps1')
    Invoke-MixedProvidersWorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-MixedProvidersVerdict' -Sample 'MixedProviders.json' `
    -Mutation @{ Step = 'network'; Field = 'exercised'; Value = $true; Criterion = 'network.exercised' }
