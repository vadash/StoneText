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
    # 'mixed' keeps the catalog-ok answers and reads the synthesize mode per one-shot spawn,
    # so the background warm-up's preview synthesis is served as MP3 instead of exiting 2. No
    # delay file is staged, so the fixture default holds: instant MP3 for the warm-up.
    return (New-SmokeStage -Smoke $smoke -Tag 'casting-automatic' -Book 'casting-automatic.epub' `
            -WorkerMode 'mixed' `
            -ExtraFiles @{
            SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
            SynthLogFile   = @{ Path = 'workers/edge/smoke-synth-log.txt'; Value = '' }
        })
}