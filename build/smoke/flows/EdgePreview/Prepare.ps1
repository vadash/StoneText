<#
.SYNOPSIS
    EdgePreview fixture staging: the scenario's own app copy, a fresh data root, and the tiny
    two-character book the real offline analysis runs on.
#>

function Invoke-EdgePreviewPrepare {
    param($smoke)
    # The live bundle edge worker runs here, so New-SmokeStage stages no fixture worker. The
    # flow analyzes the tiny engineered dialogue instead of the long tome, so the analysis
    # stays inside the run's deadline while the live Edge previews do the waiting.
    return (New-SmokeStage -Smoke $smoke -Tag 'edge-preview' -Book 'casting-automatic.epub' `
        -Bundle @('runtime/edge/python.exe', 'runtime/booknlp/python.exe'))
}
