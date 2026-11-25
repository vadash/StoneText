<#
.SYNOPSIS
    Materializes every fetch unit under .work/cache, once per unit.

.DESCRIPTION
    One unit is one marker: .work/cache/.state/<unit>.ready. A unit whose marker exists is
    skipped. A unit whose marker is absent but whose sentinel already exists is adopted: the
    marker is written and the unit is skipped, so a cache that predates the markers is not
    fetched again. -Force ignores both and runs every unit.

    Units run in a fixed order and a failure aborts the run on the spot. After each unit that
    actually ran, its marker is written and .work/cache/.generation is touched so Assemble sees
    the change. The worker manifest is rewritten at the end of every run from the cache tree;
    it carries paths only, so that costs one directory walk.

    One-time migration: .work/scratch/worker-bundle is moved to .work/cache/worker when the
    destination is absent. Both sit on one volume, so the move is a rename.

.PARAMETER Force
    Runs every unit even when its marker and sentinel already exist.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Fetch.ps1
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/CalibreBundle.ps1')

$paths = Initialize-BuildEnv -EntryPoint 'fetch'
$repo = $paths.Repo
$state = Join-Path $paths.Cache '.state'

# One-time migration: same volume, instant, and only while the destination is absent.
$legacyBundle = Join-Path $paths.Scratch 'worker-bundle'
if ((Test-Path -LiteralPath $legacyBundle) -and -not (Test-Path -LiteralPath $paths.CacheWorker)) {
    Move-Item -LiteralPath $legacyBundle -Destination $paths.CacheWorker
}

$downloadUnits = @{}
foreach ($downloadUnit in @(Get-WorkerDownloadUnits)) {
    $downloadUnits[[string]$downloadUnit.Id] = $downloadUnit
}

# Every unit carries its id, the sentinel that proves it is already materialized, and the action
# that materializes it. Unit is the module record an action needs, if any.
$units = [System.Collections.Generic.List[object]]::new()

# One download unit: the fetch unit keeps the short name, the module record keeps its own id
# (models-booknlp carries the BookNLP checkpoints).
function Add-FetchDownloadUnit {
    param(
        [Parameter(Mandatory = $true)] [string]$FetchId,
        [Parameter(Mandatory = $true)] [string]$ModuleId
    )

    $downloadUnit = $downloadUnits[$ModuleId]
    if (-not $downloadUnit) {
        throw "the worker module declares no download unit '$ModuleId'."
    }
    # Last, not first: the downloader walks files in order and aborts on the first failure,
    # so the last file exists only when the whole unit downloaded. A first-file sentinel
    # adopts a half-fetched unit and its marker then lies forever.
    $lastFile = [string](@($downloadUnit.Files)[-1])
    $units.Add([pscustomobject]@{
            Id       = "downloads-$FetchId"
            Sentinel = Join-Path $paths.CacheDownloads $lastFile
            Action   = { param($unit) Install-WorkerDownloadUnit -Paths $paths -Unit $unit }
            Unit     = $downloadUnit
        })
}

# The interpreter build reads the download cache, so its own downloads run first.
$units.Add([pscustomobject]@{
        Id       = 'python'
        # The unit ships the interpreter plus the setuptools the sdist builds need, so the
        # sentinel is the setuptools tree, not python.exe: an interpreter that predates the
        # seed would otherwise adopt and skip it forever.
        Sentinel = Join-Path $paths.CachePython 'build/Lib/site-packages/setuptools'
        Action   = { param($unused) Install-WorkerBuildPython -Paths $paths }
        Unit     = $null
    })

foreach ($download in @(
        @{ Fetch = 'booknlp'; Module = 'models-booknlp' }
        @{ Fetch = 'hf-bert'; Module = 'hf-bert' }
        @{ Fetch = 'hf-omni'; Module = 'hf-omni' }
        @{ Fetch = 'hf-stt'; Module = 'hf-stt' }
        @{ Fetch = 'spacy'; Module = 'spacy' }
        @{ Fetch = 'wheels'; Module = 'wheels' }
    )) {
    Add-FetchDownloadUnit -FetchId $download.Fetch -ModuleId $download.Module
}

foreach ($specId in @('booknlp', 'edge', 'omnivoice', 'stt')) {
    $units.Add([pscustomobject]@{
            Id       = "runtime-$specId"
            Sentinel = Join-Path (Join-Path $paths.CacheWorker 'runtime') (Join-Path $specId 'python.exe')
            Action   = { param($spec) Install-WorkerRuntimeUnit -Repo $repo -Paths $paths -SpecId $spec }
            Unit     = $specId
        })
}

$units.Add([pscustomobject]@{
        Id       = 'models'
        Sentinel = Join-Path $paths.CacheWorker 'models'
        Action   = { param($unused) Install-WorkerModelsUnit -Paths $paths }
        Unit     = $null
    })

$units.Add([pscustomobject]@{
        Id       = 'ffmpeg'
        Sentinel = Join-Path $paths.CacheVendor 'ffmpeg/bin/ffmpeg.exe'
        Action   = { param($unused) Install-FfmpegUnit -Paths $paths }
        Unit     = $null
    })

# Sentinel adoption proves only that a nested converter exists. Install-CalibreUnit verifies the
# official MSI hash; an adopted tree carries no version or hash claim in its marker.
$units.Add([pscustomobject]@{
        Id       = 'calibre'
        Sentinel = Join-Path $paths.CacheVendor 'calibre/PFiles64/Calibre2/ebook-convert.exe'
        Action   = { param($unused) Install-CalibreUnit -Paths $paths }
        Unit     = $null
    })

foreach ($component in @('cpu', 'cuda')) {
    $units.Add([pscustomobject]@{
            Id       = "phonon-$component"
            Sentinel = Join-Path $paths.CacheVendor "$component/ptts.exe"
            Action   = { param($name) Install-PhononUnit -Paths $paths -Component $name }
            Unit     = $component
        })
}

foreach ($unit in $units) {
    Write-Host "==> $($unit.Id)"
    $marker = Join-Path $state "$($unit.Id).ready"

    if (-not $Force) {
        if (Test-Path -LiteralPath $marker -PathType Leaf) {
            Write-Host '    ready; skipping'
            continue
        }
        if (Test-Path -LiteralPath $unit.Sentinel) {
            Set-BuildReady -Path $marker -Content ([ordered]@{ time = [DateTime]::UtcNow.ToString('o') })
            Write-Host '    adopting the existing cache'
            continue
        }
    }

    & $unit.Action $unit.Unit

    Set-BuildReady -Path $marker -Content ([ordered]@{ time = [DateTime]::UtcNow.ToString('o') })
    if (Test-Path -LiteralPath $paths.Generation) {
        (Get-Item -LiteralPath $paths.Generation).LastWriteTimeUtc = [DateTime]::UtcNow
    } else {
        New-Item -ItemType File -Force -Path $paths.Generation | Out-Null
    }
}

# Paths only, no hashes: written every run so a cache adopted from an older layout still ships one.
Write-WorkerManifest -Repo $repo -BundleRoot $paths.CacheWorker `
    -Destination (Join-Path $paths.CacheWorker 'worker-manifest.json')

$artifact = Join-Path $paths.CachePython 'build/python.exe'
if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
    throw "fetch produced no $artifact."
}
Write-Host 'cache is ready.'
