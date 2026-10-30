<#
.SYNOPSIS
    CastingManual fixture staging: the scenario's own app copy, the fixture edge worker staged
    over the bundle worker, and a fresh data root.
#>

function Invoke-CastingManualPrepare {
    param($smoke)
    return (New-SmokeStage -Smoke $smoke -Tag 'casting' -Book 'alice-tome1.epub' `
            -WorkerMode 'catalog-ok')
}
