<#
.SYNOPSIS
    CarryOverSurface fixture staging: the scenario's own app copy, the deterministic fixture
    analysis worker over the bundle worker, a fresh data root holding the carry-over source, and
    both committed books.
#>

function Invoke-CarryOverSurfacePrepare {
    param($smoke)
    # 'mixed' keeps the catalog-ok answers and reads the synthesize mode per one-shot spawn,
    # so the startup warm-up's preview synthesis is served as MP3 instead of exiting 2. No
    # delay file is staged, so the fixture default holds: instant MP3 for the warm-up.
    $stage = New-SmokeStage -Smoke $smoke -Tag 'carry-over' -Book 'alice-tome1.epub' `
        -WorkerMode 'mixed' `
        -ExtraFiles @{
        SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
        SynthLogFile   = @{ Path = 'workers/edge/smoke-synth-log.txt'; Value = '' }
        LlmEnvFile     = @{ Path = '.env'; Value = '' }
    }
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
    # Keep one safe alias-only Uncertain row for the optional semantic action. The committed
    # fixture stays untouched; only this scenario's staged source changes Dave's display name.
    $stagedSourcePath = Join-Path $booksDir $sourceName
    $sourceDocument = Get-Content -LiteralPath $stagedSourcePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $dave = $sourceDocument.characters | Where-Object { $_.character_id -eq 'prev-dave' }
    if ($null -eq $dave) { throw "carry-over source fixture has no prev-dave character." }
    $dave.display_name = 'Davy'
    $dave.aliases = @('Dave')
    $frank = $sourceDocument.characters | Where-Object { $_.character_id -eq 'prev-frank' }
    if ($null -eq $frank) { throw "carry-over source fixture has no prev-frank character." }
    $sourceDocument.characters = @($sourceDocument.characters) + [pscustomobject]@{
        character_id = 'prev-frankie'
        display_name = 'Frankie'
        aliases = @('Frank')
        original_ids = @('prev-frankie')
        preference = 'unrestricted'
        passage_count = 1
    }
    $sourceDocument.assignments = @($sourceDocument.assignments) + [pscustomobject]@{
        role = 'prev-frank'
        character_id = 'prev-frank'
        provider = 'edge'
        voice_id = 'en-GB-RyanNeural'
        provenance = 'manual'
    }
    $certainVoices = @{
        'prev-bob'   = 'uem82D50GRv2Dwma'
        'prev-carol' = 'zUCxzrOrugTSis03'
        'prev-eve'   = 'gfP44RlHwr2kEwk7'
    }
    foreach ($sourceId in $certainVoices.Keys) {
        $assignment = $sourceDocument.assignments | Where-Object { $_.character_id -eq $sourceId }
        if ($null -eq $assignment) { throw "carry-over source fixture has no assignment for $sourceId." }
        $assignment.provider = 'phonon'
        $assignment.voice_id = $certainVoices[$sourceId]
        $assignment.provenance = 'auto'
    }
    $sourceDocument | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $stagedSourcePath -Encoding UTF8

    $stage['SourceFileName'] = $sourceName
    $stage['ReplacementPath'] = Join-Path $stage.LaunchDir 'casting-automatic.epub'
    return $stage
}
