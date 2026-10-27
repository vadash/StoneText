# ---------------- Committed EPUB fixture books. ----------------

# The smoke's books are authored once by the test fixture project
# (tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs) and committed under
# tests/fixtures/epub with a generated fixtures.json descriptor that pins each book's size and
# SHA-256. Scenario setup copies a committed book into its staging folder and verifies the pin:
# the smoke never authors an EPUB and never touches the network.
function Get-FixtureBookDirectory {
    # This file sits one level below build/smoke, so $PSScriptRoot is the part directory.
    $smokeDir = Split-Path -Parent $PSScriptRoot
    return Join-Path (Split-Path -Parent (Split-Path -Parent $smokeDir)) 'tests/fixtures/epub'
}

function Get-FixtureBookCatalog {
    # The generated descriptor: one entry per committed book, pinned by size and SHA-256.
    $catalogPath = Join-Path (Get-FixtureBookDirectory) 'fixtures.json'
    if (-not (Test-Path $catalogPath)) {
        throw "EPUB fixture catalog missing: $catalogPath (generate it with EpubFixtureGeneratorTests)."
    }
    return Get-Content $catalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Install-FixtureBook {
    # Copies one committed fixture book into a scenario staging folder and proves the copy is
    # the pinned bytes. The destination is overwritten so a stale book from an earlier run can
    # never leak into the scenario.
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$DestinationDir)
    $fixtureDir = Get-FixtureBookDirectory
    $catalogPath = Join-Path $fixtureDir 'fixtures.json'
    $catalog = Get-FixtureBookCatalog
    $entry = $catalog.books.PSObject.Properties[$Name]
    if (-not $entry) {
        throw "EPUB fixture catalog ${catalogPath} has no entry for book '$Name'."
    }
    $book = $entry.Value
    $source = Join-Path $fixtureDir $Name
    if (-not (Test-Path $source)) { throw "committed EPUB fixture book '$Name' is missing: $source" }
    New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
    $epubPath = Join-Path $DestinationDir $Name
    Copy-Item $source $epubPath -Force

    $bytes = (Get-Item $epubPath).Length
    if ($bytes -ne [long]$book.bytes) {
        throw "EPUB fixture '$Name' size mismatch at ${epubPath}: expected $($book.bytes) bytes, got $bytes."
    }
    $sha256 = Get-BuildSha256 $epubPath
    if ($sha256 -ne $book.sha256) {
        throw "EPUB fixture '$Name' SHA-256 mismatch at ${epubPath}: expected $($book.sha256), got $sha256."
    }

    $info = [ordered]@{
        title      = $book.title
        provenance = $book.provenance
        chapters   = $book.chapters
        words      = $book.words
        epub       = $epubPath
        epubBytes  = $bytes
        epubSha256 = $sha256
    }
    if ($book.PSObject.Properties['excludedChapterProbe']) { $info.excludedChapterProbe = $book.excludedChapterProbe }
    if ($book.PSObject.Properties['characters']) { $info.characters = $book.characters }
    return $info
}
