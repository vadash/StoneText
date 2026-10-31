<#
.SYNOPSIS
    CudaSynthesis fixture: the scenario's own app copy with both pinned Phonon runtimes, the
    deterministic fixture edge worker, a fresh data root, and the tiny two-chapter book.
#>

<#
.SYNOPSIS
    Builds the fixture hashtable the CudaSynthesis parent flow reads.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, ModeFile, the synth control files, LaunchDir,
    and Book.
#>
function Invoke-CudaSynthesisPrepare {
    param($smoke)
    # The run proves the CUDA variant only when every CUDA asset is present, so the whole staged
    # folder is checked here: a missing component fails preparation by name instead of turning
    # into a provider that falls back to the CPU runtime. The CPU component stays staged because
    # the cast helper reads its catalogue from the first staged component in pin order.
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
    return (New-SmokeStage -Smoke $smoke -Tag 'cuda-synthesis' -Book 'casting-automatic.epub' `
            -WorkerMode 'mixed' `
            -Bundle @($bundle) `
            -ExtraFiles @{
            SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
            SynthDelayFile = @{ Path = 'workers/edge/smoke-synth-delay-ms.txt'; Value = '0' }
        })
}
