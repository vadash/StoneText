<#
.SYNOPSIS
    CastingAutomatic: the automatic casting pass, blocked remedies, narrator takeover, and recast repeatability.
#>

# The phase bodies live in build/smoke/flows/CastingAutomatic. The registry runs this file
# with & in a scope that ends before any phase runs, so each phase dot-sources the one part
# that holds its body; the list below is the single authority on which parts exist.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}
$null = Get-BuildPartPath -Directory (Join-Path $PSScriptRoot '../flows/CastingAutomatic') -Name @(
    'Prepare.ps1',
    'ParentFlow.ps1',
    'WorkerFlow.ps1'
)

New-SmokeScenario -Name 'CastingAutomatic' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Automatic casting pass, blocked-pass remedies, narrator takeover, and recast repeatability.' `
    -Prepare {
    param($smoke)
    . (Join-Path $PSScriptRoot '../flows/CastingAutomatic/Prepare.ps1')
    Invoke-CastingAutomaticPrepare $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    . (Join-Path $PSScriptRoot '../flows/CastingAutomatic/ParentFlow.ps1')
    Invoke-CastingAutomaticParentFlow $smoke $fixture
} `
    -WorkerFlow {
    param($worker)
    . (Join-Path $PSScriptRoot '../flows/CastingAutomatic/WorkerFlow.ps1')
    Invoke-CastingAutomaticWorkerFlow $worker
} `
    -Verdict 'Invoke-CastingAutomaticVerdict' -Sample 'CastingAutomatic.json' `
    -Mutation @{ Step = 'catalog-staging'; Field = 'fixtureWorkerPresent'; Value = $false; Criterion = 'catalog-staging.fixtureWorkerPresent' }

# Prepare.ps1     fixture staging: the app copy, the fixture edge worker, the data root
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  offline analysis, automatic pass, blocked remedies, takeover, recast
