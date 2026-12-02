<#
.SYNOPSIS
    ConversionRecovery: resume and discard of an interrupted conversion end to end.
#>

$null = Assert-SmokeFlowParts -Name 'ConversionRecovery'

New-SmokeScenario -Name 'ConversionRecovery' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile', 'Phase',
    'IntactChunkIds', 'DamagedChunkIds', 'MissingChunkIds', 'ProtectedPaths') `
    -Description 'Interrupted conversion: launch offer, resume of validated and missing chunks, finalization of both metadata copies, protected discard, then a new import (fixture analysis, no BookNLP).' `
    -Prepare {
    param($smoke)
    return (Invoke-SmokeFlowPhase -Name 'ConversionRecovery' -Phase Prepare -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    return (Invoke-SmokeFlowPhase -Name 'ConversionRecovery' -Phase ParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'ConversionRecovery' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-ConversionRecoveryVerdict' -Sample 'ConversionRecovery.json' `
    -Mutation @{ Step = 'work-tree'; Field = 'abandonedTreePresent'; Value = $true; Criterion = 'work-tree.abandonedTreePresent' }
