<#
.SYNOPSIS
    MixedProviders fixture: the scenario's own app copy with both provider runtimes, the
    deterministic fixture edge worker, a fresh data root, and the tiny two-chapter book.

.DESCRIPTION
    The conversion has to finish inside the scenario's worker timeout, so the book is the
    committed 123-word fixture rather than a public-domain tome: synthesis produces a handful of
    chunks, the export produces one part per chapter, and the analysis still runs the real
    bundled BookNLP worker offline.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Hashtable with AppDir, DataRoot, BookStem, ModeFile, LaunchDir, and Book.
#>
function Invoke-MixedProvidersPrepare {
    param($smoke)
    # Fresh app copy per run. The deterministic fixture edge worker is staged OVER the bundle's
    # real worker script because the app hardcodes that path and has no provider override seam;
    # 'mixed' serves the fixture catalog and reads its synthesize mode per one-shot spawn, so the
    # live Edge service is never exercised. The evidence says so.
    $appDir = Join-Path $smoke.SmokeRoot 'mixed-providers-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name 'mixed providers app staging' -ArgumentList @(
        $smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    # The run needs both provider runtimes and the analysis worker: the Edge side is the fixture,
    # the Phonon side is the pinned local bundle, and the export needs the bundled FFprobe.
    foreach ($required in @(
            'runtime/booknlp/python.exe'
            'runtime/phonon/ptts.exe'
            'runtime/phonon/voices.jsonl'
            'runtime/phonon/model'
            'runtime/ffmpeg/ffprobe.exe'
        )) {
        if (-not (Test-Path -LiteralPath (Join-Path $appDir $required))) {
            throw "publish output has no $required; run build/Invoke-Checks.ps1 -Mode Publish first."
        }
    }
    $modeFile = Install-FixtureEdgeWorker -AppDir $appDir -Mode 'mixed'
    $edgeWorkerDir = Join-Path $appDir 'workers/edge'
    # The fixture writes an MP3 for each Edge chunk, so the committed chunk set holds one
    # container per provider. No delay: the run only has to outlast the sampling interval.
    Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Value 'synthesize-mp3' -Encoding Ascii
    Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt') -Value '0' -Encoding Ascii

    $dataRoot = Join-Path $smoke.SmokeRoot 'mixed-providers-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

    $bookInfo = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{
        AppDir    = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'
        ModeFile = $modeFile
        LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
    }
}
