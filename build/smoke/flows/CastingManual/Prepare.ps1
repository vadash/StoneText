<#
.SYNOPSIS
    CastingManual fixture staging: the scenario's own app copy, the fixture edge worker
    staged over the bundle worker, and a fresh data root.
#>

function Invoke-CastingManualPrepare {
    param($smoke)
    # Fresh app copy per run; the deterministic fixture edge worker is staged OVER
    # the bundle's real worker script because the app hardcodes that path and has
    # no provider override seam. This scenario's catalog is therefore the
    # deterministic fixture, never the live Edge service; the evidence says so.
    $appDir = Join-Path $smoke.SmokeRoot 'casting-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name 'casting app staging' -ArgumentList @(
        $smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
        throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
    }
    $modeFile = Install-FixtureEdgeWorker -AppDir $appDir

    $dataRoot = Join-Path $smoke.SmokeRoot 'casting-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    $bookInfo = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{
        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
        ModeFile = $modeFile
        LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
    }
}
