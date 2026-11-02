<#
.SYNOPSIS
    EdgePreview: the live Edge TTS catalog, the warm-up pass, a real live preview miss/stop/hit,
    the v4 shell driven around them, and the production audio probes.
#>

$null = Assert-SmokeFlowParts -Name 'EdgePreview'

New-SmokeScenario -Name 'EdgePreview' -OptIn -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'Drives the real Edge TTS service end to end on the v4 shell: catalog, warm-up, a live preview miss/stop/hit, keyboard, spoken names, and the Replace bar (needs internet and audio).' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'EdgePreview' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'EdgePreview' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'EdgePreview' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-EdgePreviewVerdict' -Sample 'EdgePreview.json' `
    -Mutation @{ Step = 'live-catalog'; Field = 'uiRowCount'; Value = 0; Criterion = 'live-catalog.uiRowCount' }

# Prepare.ps1     fixture staging: the app copy, the data root, the tiny dialogue and the second book
# ParentFlow.ps1  app launch, worker job, the record's live-catalog step, and the evidence report
# WorkerFlow.ps1  warm-up, drop, real analysis, randomize, live previews, keyboard, names, Replace
