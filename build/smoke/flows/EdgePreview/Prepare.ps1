<#
.SYNOPSIS
    EdgePreview fixture staging: the scenario's own app copy, a fresh data root, the tiny
    two-character book the real offline analysis runs on, and the second committed book the
    Replace bar stages.
#>

function Invoke-EdgePreviewPrepare {
    param($smoke)
    # The live bundle edge worker runs here, so New-SmokeStage stages no fixture worker. The
    # casting screen needs a character to prove its preference source, so the flow analyzes the
    # tiny engineered dialogue (the same book CastingAutomatic uses) instead of the long tome;
    # the analysis stays inside the run's deadline while the live Edge previews do the waiting.
    $stage = New-SmokeStage -Smoke $smoke -Tag 'edge-preview' -Book 'casting-automatic.epub' `
        -Bundle @('runtime/edge/python.exe', 'runtime/booknlp/python.exe')
    # The Replace bar's Import-button entry picks from the dialog's start folder, which is the
    # launch folder the app runs in, so the second committed book is installed beside the first.
    $null = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir $stage.LaunchDir
    return $stage
}
