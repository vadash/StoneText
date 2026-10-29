<#
.SYNOPSIS
    CastingManual: the manual casting screen end to end over a deterministic fixture worker.
#>

# The phase bodies live in build/smoke/flows/CastingManual. The registry runs this file
# with & in a scope that ends before any phase runs, so each phase dot-sources the one part
# that holds its body; the list below is the single authority on which parts exist.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}
$null = Get-BuildPartPath -Directory (Join-Path $PSScriptRoot '../flows/CastingManual') -Name @(
    'Prepare.ps1',
    'ParentFlow.ps1',
    'WorkerFlow.ps1'
)

New-SmokeScenario -Name 'CastingManual' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Manual casting screen end to end with a deterministic fixture worker (minutes-scale analysis).' `
    -Prepare {
    param($smoke)
    . (Join-Path $PSScriptRoot '../flows/CastingManual/Prepare.ps1')
    Invoke-CastingManualPrepare $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    . (Join-Path $PSScriptRoot '../flows/CastingManual/ParentFlow.ps1')
    Invoke-CastingManualParentFlow $smoke $fixture
} `
    -WorkerFlow {
    param($worker)
    . (Join-Path $PSScriptRoot '../flows/CastingManual/WorkerFlow.ps1')
    Invoke-CastingManualWorkerFlow $worker
} `
    -Verdict 'Invoke-CastingManualVerdict' -Sample 'CastingManual.json' `
    -Mutation @{ Step = 'catalog-staging'; Field = 'modeFilePresent'; Value = $false; Criterion = 'catalog-staging.modeFilePresent' }

# Prepare.ps1     fixture staging: the app copy, the fixture edge worker, the data root
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  analysis, assignments, the modal, the filter sweeps, the outage refresh
