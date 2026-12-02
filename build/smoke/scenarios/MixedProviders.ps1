<#
.SYNOPSIS
    MixedProviders: one book cast across both speech providers, converted, exported, and observed.
#>

$null = Assert-SmokeFlowParts -Name 'MixedProviders'

New-SmokeScenario -Name 'MixedProviders' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Mixed-provider cast and conversion: Edge plus Phonon chunks, exported parts'' own container probes, and the children''s scheduling observed (fixture analysis, no BookNLP).' `
    -Prepare {
    param($smoke)
    return (Invoke-SmokeFlowPhase -Name 'MixedProviders' -Phase Prepare -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    return (Invoke-SmokeFlowPhase -Name 'MixedProviders' -Phase ParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'MixedProviders' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-MixedProvidersVerdict' -Sample 'MixedProviders.json' `
    -Mutation @{ Step = 'app-exit'; Field = 'exitCode'; Value = 1; Criterion = 'app-exit.exitCode' }
