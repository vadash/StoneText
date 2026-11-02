<#
.SYNOPSIS
    CastingManual fixture staging: the scenario's own app copy, the fixture edge worker staged
    over the bundle worker, a fresh data root, and both committed books in the import folder.
#>

function Invoke-CastingManualPrepare {
    param($smoke)
    $stage = New-SmokeStage -Smoke $smoke -Tag 'casting' -Book 'alice-tome1.epub' `
        -WorkerMode 'catalog-ok'
    # The Replace bar's Import-button entry picks from the dialog's start folder, which is the
    # launch folder the app runs in, so the second committed book is installed beside the first.
    $null = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir $stage.LaunchDir
    return $stage
}
