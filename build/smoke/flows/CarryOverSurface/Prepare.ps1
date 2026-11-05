<#
.SYNOPSIS
    CarryOverSurface fixture staging: the scenario's own app copy, the deterministic fixture
    analysis worker over the bundle worker, a fresh data root holding the carry-over source, and
    both committed books.
#>

function Invoke-CarryOverSurfacePrepare {
    param($smoke)
    $stage = New-SmokeStage -Smoke $smoke -Tag 'carry-over' -Book 'alice-tome1.epub' `
        -WorkerMode 'catalog-ok'
    # The Replace bar's Import-button entry picks from the dialog's start folder, which is the
    # launch folder the app runs in, so the second committed book is installed beside the first.
    $null = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir $stage.LaunchDir
    Install-FixtureAnalysisWorker -AppDir $stage.AppDir

    # The picker opens at <DATA>/books and lists *.json, so the source document is staged there
    # under the name the exporter writes for it. The fixture is committed rather than exported,
    # which the parent's report block states.
    $sourceName = 'series-book-1--0f1e2d.json'
    $sourcePath = Join-Path $repo "tests/fixtures/metadata/$sourceName"
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "carry-over source fixture missing: $sourcePath"
    }
    $booksDir = Join-Path $stage.DataRoot 'books'
    New-Item -ItemType Directory -Force -Path $booksDir | Out-Null
    Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $booksDir $sourceName) -Force

    $stage['SourceFileName'] = $sourceName
    $stage['ReplacementPath'] = Join-Path $stage.LaunchDir 'casting-automatic.epub'
    return $stage
}
