<#
.SYNOPSIS
    CastingManual: the manual casting screen end to end over a deterministic fixture worker.
#>

$null = Assert-SmokeFlowParts -Name 'CastingManual'

New-SmokeScenario -Name 'CastingManual' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Manual casting screen end to end with a deterministic fixture worker (minutes-scale analysis).' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'CastingManual' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'CastingManual' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'CastingManual' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-CastingManualVerdict' -Sample 'CastingManual.json' `
    -Mutation @{ Step = 'catalog-staging'; Field = 'modeFilePresent'; Value = $false; Criterion = 'catalog-staging.modeFilePresent' }

# Prepare.ps1     fixture staging: the app copy, the fixture edge worker, the data root
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  analysis, assignments, the modal, the filter sweeps, the outage refresh
