<#
.SYNOPSIS
    EdgePreview: the live Edge TTS catalog, previews, cancellation, the production preview
    player's decoded playback, and MP3 output on the scenario's per-run ghost desktop.
#>

# The phase bodies live in build/smoke/flows/EdgePreview. The registry runs this file with &
# in a scope that ends before any phase runs, so each phase dot-sources the one part that
# holds its body; the list below is the single authority on which parts exist.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}
$null = Get-BuildPartPath -Directory (Join-Path $PSScriptRoot '../flows/EdgePreview') -Name @(
    'Prepare.ps1',
    'ParentFlow.ps1',
    'WorkerFlow.ps1'
)

New-SmokeScenario -Name 'EdgePreview' -OptIn -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'Drives the real Edge TTS catalog, audible previews, cancellation, decoded playback, and MP3 output (needs internet and audio).' `
    -Prepare {
    param($smoke)
    . (Join-Path $PSScriptRoot '../flows/EdgePreview/Prepare.ps1')
    Invoke-EdgePreviewPrepare $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    . (Join-Path $PSScriptRoot '../flows/EdgePreview/ParentFlow.ps1')
    Invoke-EdgePreviewParentFlow $smoke $fixture
} `
    -WorkerFlow {
    param($worker)
    . (Join-Path $PSScriptRoot '../flows/EdgePreview/WorkerFlow.ps1')
    Invoke-EdgePreviewWorkerFlow $worker
} `
    -Verdict 'Invoke-EdgePreviewVerdict'

# Prepare.ps1     fixture staging: the app copy, the data root, the fixture tome
# ParentFlow.ps1  app launch, worker job, and the evidence report
# WorkerFlow.ps1  live catalog, previews, cancellation, release, format probe, PCM playback
