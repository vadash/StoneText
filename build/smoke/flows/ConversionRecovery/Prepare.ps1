<#
.SYNOPSIS
    The ConversionRecovery fixture: a staged app copy with the fixture edge worker, the seeded
    data root the discard must leave untouched, and the source book.
#>

<#
.SYNOPSIS
    Builds the fixture hashtable the ConversionRecovery parent flow reads.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, ModeFile, the synth control files, LaunchDir,
    Book, and Protected.
#>
function Invoke-ConversionRecoveryPrepare {
    param($smoke)
    # Slow synthesis so the first run is still mid-synthesis when the worker kills it. An
    # existing log file is what makes the fixture append the chunk ids it synthesized.
    $stage = New-SmokeStage -Smoke $smoke -Tag 'recovery' -Book 'casting-automatic.epub' `
        -WorkerMode 'mixed' `
        -ExtraFiles @{
        SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-slow' }
        SynthDelayFile = @{ Path = 'workers/edge/smoke-synth-delay-ms.txt'; Value = '4000' }
        SynthLogFile   = @{ Path = 'workers/edge/smoke-synth-log.txt'; Value = '' }
    }

    # DATA-root files the discard must never touch: custom voices, an unrelated work folder
    # (no snapshot/recovery pair, so discovery ignores it), and finished output files.
    $protected = @(
        'custom-voices/pack.bin'
        'work/keep-out/notes.txt'
        'output/recovery-book--x/audio.opus'
        'output/recovery-book--x.json'
    )
    $protectedState = @()
    foreach ($relative in $protected) {
        $path = Join-Path $stage.DataRoot $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Set-Content -Path $path -Value ('protected fixture bytes for ' + $relative) -Encoding ASCII
        $protectedState += [ordered]@{
            relative = $relative
            bytes    = [long](Get-Item -LiteralPath $path).Length
            sha256   = Get-BuildSha256 $path
        }
    }
    $stage['Protected'] = $protectedState
    # The recovery is under test, not the analysis: the canned two-character fixture answers
    # the handshake in under a second, so no BookNLP model runs here. BookAnalysis stays the
    # one live offline-analysis proof.
    Install-FixtureAnalysisWorker -AppDir $stage.AppDir -FixtureWorker 'casting_automatic_analysis_worker.py'
    $stage['AnalysisSubstitution'] = 'fixture analysis worker tests/fixtures/workers/casting_automatic_analysis_worker.py (canned Marcus/Ella result for casting-automatic.epub); the real BookNLP model was NOT exercised'
    return $stage
}
