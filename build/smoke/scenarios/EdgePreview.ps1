<#
.SYNOPSIS
    EdgePreview: the live Edge TTS catalog, one real live preview miss/stop/hit, and the
    production audio probes.
#>
$null = Assert-SmokeFlowParts -Name 'EdgePreview'

New-SmokeScenario -Name 'EdgePreview' -OptIn -TimeoutSeconds 600 `
    -Description 'Drives the real Edge TTS service end to end: live catalog, one live preview miss/stop/hit, MP3 frame check, and WAV playback (needs internet and audio).' `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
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
    -Mutation @{ Step = 'app-exit'; Field = 'exitCode'; Value = 1; Criterion = 'app-exit.exitCode' }

# Prepare.ps1     fixture staging: the app copy, the data root, and the tiny dialogue book
# ParentFlow.ps1  app launch, worker job, the record's live-catalog step, and the evidence report
# WorkerFlow.ps1  warm-up, drop, real analysis, one live preview miss/stop/hit, MP3 check, WAV playback
