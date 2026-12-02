<#
.SYNOPSIS
    MixedProviders fixture: the scenario's own app copy with both provider runtimes, the
    deterministic fixture edge worker, a fresh data root, and the tiny two-chapter book.

.DESCRIPTION
    The conversion has to finish inside the scenario's worker timeout, so the book is the
    committed 123-word fixture rather than a public-domain tome: synthesis produces a handful of
    chunks, the export produces one part per chapter, and the analysis is the canned
    two-character fixture worker, not the bundled BookNLP model.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, ModeFile, the synth control files, LaunchDir,
    and Book.
#>
function Invoke-MixedProvidersPrepare {
    param($smoke)
    # The run needs both provider runtimes and the analysis worker: the Edge side is the fixture,
    # the Phonon side is every component the pin stages, and the export needs the bundled FFprobe.
    # Each component is checked as a whole staged folder, so a missing tool or catalogue fails
    # preparation by name rather than mid-run.
    # 'mixed' serves the fixture catalog and reads its synthesize mode per one-shot spawn, so the
    # live Edge service is never exercised.
    #
    # The fixture writes an MP3 for each Edge chunk, so the committed chunk set holds one
    # container per provider. No delay: the run only has to outlast the sampling interval.
    $phononPin = Get-Content -LiteralPath (Join-Path $smoke.Repo 'build/phonon-manifest.json') -Raw | ConvertFrom-Json
    $bundle = [System.Collections.Generic.List[string]]::new()
    foreach ($component in @($phononPin.components)) { $bundle.Add([string]$component.staged_path) }
    $bundle.Add('runtime/booknlp/python.exe')
    $bundle.Add('runtime/ffmpeg/ffprobe.exe')
    $stage = New-SmokeStage -Smoke $smoke -Tag 'mixed-providers' -Book 'casting-automatic.epub' `
        -WorkerMode 'mixed' `
        -Bundle @($bundle) `
        -ExtraFiles @{
        SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
        SynthDelayFile = @{ Path = 'workers/edge/smoke-synth-delay-ms.txt'; Value = '0' }
    }
    # The conversion is under test, not the analysis: the canned two-character fixture
    # answers the handshake in under a second, so no BookNLP model runs here. BookAnalysis
    # stays the one live offline-analysis proof.
    Install-FixtureAnalysisWorker -AppDir $stage.AppDir -FixtureWorker 'casting_automatic_analysis_worker.py'
    $stage['AnalysisSubstitution'] = 'fixture analysis worker tests/fixtures/workers/casting_automatic_analysis_worker.py (canned Marcus/Ella result for casting-automatic.epub); the real BookNLP model was NOT exercised'
    return $stage
}
