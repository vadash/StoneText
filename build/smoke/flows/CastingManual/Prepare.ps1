<#
.SYNOPSIS
    CastingManual fixture staging: the scenario's own app copy, the fixture edge worker staged
    over the bundle worker, a fresh data root, and both committed books in the import folder.
#>

function Invoke-CastingManualPrepare {
    param($smoke)
    # 'mixed' keeps the catalog-ok answers and reads the synthesize mode per one-shot spawn,
    # so the startup warm-up's preview synthesis is served as MP3 instead of exiting 2. No
    # delay file is staged, so the fixture defaults hold: instant MP3 for the warm-up and the
    # 4 s pause for the proof's slow synthesis.
    $stage = New-SmokeStage -Smoke $smoke -Tag 'casting' -Book 'alice-tome1.epub' `
        -WorkerMode 'mixed' `
        -ExtraFiles @{
        SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
        SynthLogFile   = @{ Path = 'workers/edge/smoke-synth-log.txt'; Value = '' }
    }
    # The Replace bar's Import-button entry picks from the dialog's start folder, which is the
    # launch folder the app runs in, so the second committed book is installed beside the first.
    $null = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir $stage.LaunchDir
    return $stage
}