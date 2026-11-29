<#
.SYNOPSIS
    CarryOverSurface: the cast carry-over surface end to end over a deterministic 500-character
    fixture worker.
#>

$null = Assert-SmokeFlowParts -Name 'CarryOverSurface'

New-SmokeScenario -Name 'CarryOverSurface' -OptIn -TimeoutSeconds 1200 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'SourceFileName', 'ReplacementPath', 'CharacterCount', 'LlmEnvFile') `
    -Description 'Carry-over surface end to end over a deterministic 500-character fixture worker.' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'CarryOverSurface' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'CarryOverSurface' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'CarryOverSurface' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-CarryOverSurfaceVerdict' -Sample 'CarryOverSurface.json' `
-Mutation @{ Step = 'app-exit'; Field = 'exitCode'; Value = 1; Criterion = 'app-exit.exitCode' }

# Prepare.ps1     fixture staging: the app copy, the fixture analysis worker, the source document
# ParentFlow.ps1  app launch, worker job, and the evidence report with its substitutions
# WorkerFlow.ps1  catalog read, source pick, pending review, offline semantic failure, Select
#                 certain, Apply selected, Drop, Refresh/Reconfirm, labels, preview, import lock
