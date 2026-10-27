<#
.SYNOPSIS
    CastingAutomatic fixture staging: the scenario's own app copy, the fixture edge worker
    staged over the bundle worker, and a fresh data root.
#>

function Invoke-CastingAutomaticPrepare {
    param($smoke)
    # Opt-in automatic-casting sibling of CastingManual: identical staging (fresh
    # app copy, fixture edge worker over the bundle worker, catalog-ok mode) and
    # the same real offline BookNLP analysis, over a tiny engineered two-character
    # dialogue; the driver then exercises the automatic pass end to end.
    $appDir = Join-Path $smoke.SmokeRoot 'casting-automatic-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name 'casting automatic app staging' -ArgumentList @(
        $smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
        throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
    }
    $modeFile = Install-FixtureEdgeWorker -AppDir $appDir

    $dataRoot = Join-Path $smoke.SmokeRoot 'casting-automatic-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    $bookInfo = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{
        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'
        ModeFile = $modeFile
        LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
    }
}
