<#
.SYNOPSIS
    EdgePreview: the live Edge TTS catalog, previews, cancellation, the production preview
    player's decoded playback, and MP3 output on the scenario's per-run ghost desktop.
#>

$null = Assert-SmokeFlowParts -Name 'EdgePreview'

New-SmokeScenario -Name 'EdgePreview' -OptIn -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'Drives the real Edge TTS catalog, audible previews, cancellation, decoded playback, and MP3 output (needs internet and audio).' `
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
    -Verdict 'Invoke-EdgePreviewVerdict'

# Prepare.ps1     fixture staging: the app copy, the data root, the fixture tome
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  live catalog, previews, cancellation, release, format probe, PCM playback
