# ---------------- Scenario staging. ----------------

<#
.SYNOPSIS
    Stages one scenario's app copy and fixture inputs, and returns the fixture map its parent
    flow reads.

.DESCRIPTION
    The opt-in scenarios stage the same skeleton: mirror the publish output into their own app
    copy, assert the bundle paths, install the deterministic fixture edge worker over the bundle
    worker, write fixture control files, reset the data root, and copy the fixture book. A
    scenario passes only the values that differ.

    The fixture edge worker is staged OVER the bundle's real worker script because the app
    hardcodes that path and has no provider override seam. A scenario that stages it therefore
    serves the deterministic fixture catalog, never the live Edge service, and the evidence says
    so.

.PARAMETER Smoke
    The scenario parent context.

.PARAMETER Tag
    Staging tag. The app copy is <Tag>-app and the data root <Tag>-data under the smoke root.

.PARAMETER Book
    Committed fixture book file name, installed into the shared book-launch folder.

.PARAMETER Bundle
    Bundle paths relative to the app copy that the mirror must produce.

.PARAMETER WorkerMode
    Initial fixture dispatcher mode. Omit it to keep the bundle's live worker and stage no
    fixture worker.

.PARAMETER ExtraFiles
    Control files to write under the app copy, keyed by the result key the parent flow reads.
    Each entry is @{ Path = <path relative to the app copy>; Value = <file text> }.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, ModeFile when a fixture worker is staged,
    LaunchDir, Book, and one entry per ExtraFiles key.
#>
function New-SmokeStage {
    param(
        [Parameter(Mandatory)] $Smoke,
        [Parameter(Mandatory)] [string]$Tag,
        [Parameter(Mandatory)] [string]$Book,
        [string[]]$Bundle = @('runtime/booknlp/python.exe'),
        [string]$WorkerMode,
        [hashtable]$ExtraFiles = @{}
    )

    $appDir = Join-Path $Smoke.SmokeRoot "$Tag-app"
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-BuildRobocopy -Name "$($Tag -replace '-', ' ') app staging" -ArgumentList @(
        $Smoke.PublishDir, $appDir,
        '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
    foreach ($required in $Bundle) {
        if (-not (Test-Path -LiteralPath (Join-Path $appDir $required))) {
            throw "publish output has no $required; run build/Invoke-Checks.ps1 -Mode Publish -Manual first."
        }
    }

    $modeFile = $null
    if ($WorkerMode) { $modeFile = Install-FixtureEdgeWorker -AppDir $appDir -Mode $WorkerMode }

    $extraPaths = [ordered]@{}
    foreach ($key in $ExtraFiles.Keys) {
        $entry = $ExtraFiles[$key]
        $path = Join-Path $appDir $entry.Path
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Set-Content -Path $path -Value $entry.Value -Encoding Ascii
        $extraPaths[$key] = $path
    }

    $dataRoot = Join-Path $Smoke.SmokeRoot "$Tag-data"
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

    $launchDir = Join-Path $Smoke.SmokeRoot 'book-launch'
    $bookInfo = Install-FixtureBook -Name $Book -DestinationDir $launchDir

    $stage = [ordered]@{
        AppDir   = $appDir
        DataRoot = $dataRoot
        BookStem = ($Book -replace '\.epub$', '')
    }
    if ($modeFile) { $stage['ModeFile'] = $modeFile }
    $stage['LaunchDir'] = $launchDir
    $stage['Book'] = $bookInfo
    foreach ($key in $extraPaths.Keys) { $stage[$key] = $extraPaths[$key] }
    return $stage
}
