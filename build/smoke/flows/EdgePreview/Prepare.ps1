<#
.SYNOPSIS
    EdgePreview fixture staging: the scenario's own app copy, a fresh data root, and the
    committed fixture tome for an offline import.
#>

function Invoke-EdgePreviewPrepare {
    param($smoke)
    $appDir = Join-Path $smoke.SmokeRoot 'edge-preview-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name 'edge preview app staging' -ArgumentList @(
        $smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    if (-not (Test-Path (Join-Path $appDir 'runtime/edge/python.exe'))) {
        throw "publish output has no staged edge worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
    }
    $dataRoot = Join-Path $smoke.SmokeRoot 'edge-preview-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    # Any EPUB works: the casting phases need only a live import, no analysis. The
    # committed fixture tome keeps the run offline and the picker staging honest.
    $bookInfo = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{
        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
        LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
    }
}
