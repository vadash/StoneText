<#
.SYNOPSIS
    EdgePreview fixture staging: the scenario's own app copy, a fresh data root, and the
    committed fixture tome for an offline import.
#>

function Invoke-EdgePreviewPrepare {
    param($smoke)
    # The live bundle edge worker runs here, so New-SmokeStage stages no fixture worker. Any
    # EPUB works: the casting phases need only a live import, no analysis. The committed fixture
    # tome keeps the run offline and the picker staging honest.
    return (New-SmokeStage -Smoke $smoke -Tag 'edge-preview' -Book 'alice-tome1.epub' `
            -Bundle 'runtime/edge/python.exe')
}
