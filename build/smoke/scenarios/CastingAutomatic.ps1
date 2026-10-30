<#
.SYNOPSIS
    CastingAutomatic: the automatic casting pass, blocked remedies, narrator takeover, and recast repeatability.
#>

$null = Assert-SmokeFlowParts -Name 'CastingAutomatic'

New-SmokeScenario -Name 'CastingAutomatic' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Automatic casting pass, blocked-pass remedies, narrator takeover, and recast repeatability.' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'CastingAutomatic' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'CastingAutomatic' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'CastingAutomatic' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-CastingAutomaticVerdict' -Sample 'CastingAutomatic.json' `
    -Mutation @{ Step = 'catalog-staging'; Field = 'fixtureWorkerPresent'; Value = $false; Criterion = 'catalog-staging.fixtureWorkerPresent' }

# Prepare.ps1     fixture staging: the app copy, the fixture edge worker, the data root
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  offline analysis, automatic pass, blocked remedies, takeover, recast
