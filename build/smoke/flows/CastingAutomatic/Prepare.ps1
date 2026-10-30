<#
.SYNOPSIS
    CastingAutomatic fixture staging: the scenario's own app copy, the fixture edge worker
    staged over the bundle worker, a fresh data root, and the tiny two-character dialogue.
#>

function Invoke-CastingAutomaticPrepare {
    param($smoke)
    # Opt-in automatic-casting sibling of CastingManual: identical staging, and the same real
    # offline BookNLP analysis over a tiny engineered two-character dialogue, so the run fits
    # inside the worker timeout while the driver exercises the automatic pass end to end.
    return (New-SmokeStage -Smoke $smoke -Tag 'casting-automatic' -Book 'casting-automatic.epub' `
            -WorkerMode 'catalog-ok')
}
