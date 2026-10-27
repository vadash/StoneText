<#
.SYNOPSIS
    The ConversionRecovery fixture: a fresh app copy, the staged fixture edge worker, the
    seeded data root the discard must leave untouched, and the source book.
#>

<#
.SYNOPSIS
    Builds the fixture hashtable the ConversionRecovery parent flow reads.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Hashtable with AppDir, DataRoot, BookStem, ModeFile, the synth control files, LaunchDir,
    Book, and Protected.
#>
function New-ConversionRecoveryFixture {
    param($smoke)
    # Fresh app copy per run. The deterministic fixture edge worker is staged OVER the
    # bundle's real worker script because the app hardcodes that path and has no provider
    # override seam; in 'mixed' mode it serves the fixture catalog and reads its synthesize
    # mode from smoke-synth-mode.txt at each one-shot spawn. The live Edge service is never
    # exercised, and the evidence says so.
    $appDir = Join-Path $smoke.SmokeRoot 'recovery-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name 'conversion recovery app staging' -ArgumentList @(
        $smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
        throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
    }
    $modeFile = Install-FixtureEdgeWorker -AppDir $appDir -Mode 'mixed'
    $edgeWorkerDir = Join-Path $appDir 'workers/edge'
    $synthModeFile = Join-Path $edgeWorkerDir 'smoke-synth-mode.txt'
    $synthDelayFile = Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt'
    $synthLogFile = Join-Path $edgeWorkerDir 'smoke-synth-log.txt'
    # Slow synthesis so the first run is still mid-synthesis when the worker kills it.
    Set-Content -Path $synthModeFile -Value 'synthesize-slow' -Encoding Ascii
    Set-Content -Path $synthDelayFile -Value '4000' -Encoding Ascii
    # An existing log file is what makes the fixture append the chunk ids it synthesized.
    Set-Content -Path $synthLogFile -Value '' -Encoding Ascii

    $dataRoot = Join-Path $smoke.SmokeRoot 'recovery-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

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
        $path = Join-Path $dataRoot $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Set-Content -Path $path -Value ('protected fixture bytes for ' + $relative) -Encoding ASCII
        $protectedState += [ordered]@{
            relative = $relative
            bytes    = [long](Get-Item -LiteralPath $path).Length
            sha256   = Get-BuildSha256 $path
        }
    }

    $bookInfo = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{
        AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'
        ModeFile  = $modeFile
        SynthModeFile = $synthModeFile; SynthDelayFile = $synthDelayFile; SynthLogFile = $synthLogFile
        LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
        Protected = $protectedState
    }
}
