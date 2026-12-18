<#
.SYNOPSIS
    Materializes every fetch unit under .work/cache, once per unit.

.DESCRIPTION
    One unit is one marker: .work/cache/.state/<unit>.ready. The marker records the unit's
    deterministic input hash alongside its time, so editing a pin, manifest, requirements file, or
    patch invalidates every affected unit automatically. A unit is skipped only when its marker
    matches the current input hash and its final-artifact sentinel exists. A unit whose marker is
    absent but whose sentinel already exists is adopted: the marker is written and the unit is
    skipped, so a cache that predates the markers is not fetched again. -Force ignores both and
    runs every unit.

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
$workerPins = Get-WorkerPins

# Deterministic SHA-256 over a UTF-8 string; unit input hashes compare pins and build inputs.
function Get-FetchTextHash {
    param([AllowEmptyString()] [string]$Text)

    $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$Text)
    return ([System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes))).ToLowerInvariant()
}

# SHA-256 over a file's bytes, or a fixed marker when the file is absent.
function Get-FetchFileHash {
    param([Parameter(Mandatory = $true)] [string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return 'missing' }
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        return ([System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($stream))).ToLowerInvariant()
    } finally {
        $stream.Dispose()
    }
}

# Stable text for a nested record, so a hashtable's enumeration order cannot change a unit hash.
function ConvertTo-FetchCanonicalText {
    param($Value)

    if ($null -eq $Value) { return 'null' }
    if ($Value -is [System.Collections.IDictionary]) {
        $parts = [System.Collections.Generic.List[string]]::new()
        foreach ($key in @($Value.Keys | ForEach-Object { [string]$_ } | Sort-Object)) {
            $parts.Add("$key=$(ConvertTo-FetchCanonicalText $Value[$key])")
        }
        return '{' + ($parts -join ';') + '}'
    }
    if ($Value -is [System.Collections.IEnumerable] -and $Value -isnot [string]) {
        $parts = [System.Collections.Generic.List[string]]::new()
        foreach ($item in $Value) { $parts.Add((ConvertTo-FetchCanonicalText $item)) }
        return '[' + ($parts -join ',') + ']'
    }
    return [string]$Value
}

# The defining inputs of a runtime unit: the spec record, its constraints/requirements file, its
# owned patch source, and the rail code that executes it.
function Get-FetchRuntimeHash {
    param(
        [Parameter(Mandatory = $true)] [string]$RepoPath,
        [Parameter(Mandatory = $true)] $Spec
    )

    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add((ConvertTo-FetchCanonicalText $Spec))
    if ($Spec.ContainsKey('Constraints') -and $Spec.Constraints) {
        $parts.Add('constraints=' + (Get-FetchFileHash -Path (Join-Path $RepoPath ([string]$Spec.Constraints))))
    }
    if ($Spec.ContainsKey('Patch') -and $Spec.Patch -and $Spec.Patch.Source) {
        $parts.Add('patch=' + (Get-FetchFileHash -Path (Join-Path $RepoPath ([string]$Spec.Patch.Source))))
    }
    foreach ($relative in @(
            'build/bundle/rail/Templates.ps1', 'build/bundle/rail/Plan.ps1',
            'build/bundle/rail/Assembly.ps1', 'build/bundle/PackageRecord.ps1'
        )) {
        $parts.Add("$relative=" + (Get-FetchFileHash -Path (Join-Path $RepoPath $relative)))
    }
    return Get-FetchTextHash -Text ($parts -join "`n")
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
    $signature = (@($downloadUnit.Files) | ForEach-Object {
            "$_=$($workerPins[[string]$_].url)"
        }) -join "`n"
    $units.Add([pscustomobject]@{
            Id        = "downloads-$FetchId"
            Sentinel  = Join-Path $paths.CacheDownloads $lastFile
            Action    = { param($unit) Install-WorkerDownloadUnit -Paths $paths -Unit $unit }
            Unit      = $downloadUnit
            InputHash = Get-FetchTextHash -Text $signature
        })
}

# The interpreter build reads the download cache, so its own downloads run first.
Add-FetchDownloadUnit -FetchId 'python' -ModuleId 'python'

$pythonDownload = $downloadUnits['python']
$pythonSignature = (@($pythonDownload.Files) | ForEach-Object {
        "$_=$($workerPins[[string]$_].url)"
    }) -join "`n"
$pythonSignature += "`nstage=" + (Get-FetchFileHash -Path (Join-Path $PSScriptRoot 'bundle/worker-install/Stage.ps1'))

$units.Add([pscustomobject]@{
        Id        = 'python'
        # The unit ships the interpreter plus the setuptools the sdist builds need, so the
        # sentinel is the setuptools tree, not python.exe: an interpreter that predates the
        # seed would otherwise adopt and skip it forever.
        Sentinel  = Join-Path $paths.CachePython 'build/Lib/site-packages/setuptools'
        Action    = { param($unused) Install-WorkerBuildPython -Paths $paths }
        Unit      = $null
        InputHash = Get-FetchTextHash -Text $pythonSignature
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

$runtimeSpecs = @(Get-WorkerRuntimeSpecs)
foreach ($specId in @('booknlp', 'edge', 'shared-cu128', 'omnivoice', 'stt')) {
    $spec = $runtimeSpecs | Where-Object { $_.Name -eq $specId } | Select-Object -First 1
    if (-not $spec) { throw "worker runtime spec not found: $specId" }
    $packagesOnly = $spec.ContainsKey('PackagesOnly') -and [bool]$spec.PackagesOnly
    $runtimeWorkers = Join-Path (Join-Path $paths.CacheWorker 'workers') $specId
    $runtimePackages = Join-Path (Join-Path $paths.CacheWorker 'runtime') (Join-Path $specId 'packages')
    if ($packagesOnly) {
        # A packages-only runtime has no worker source; both shared torch packages are the
        # final artifacts after the hard-link step.
        $sentinel = Join-Path $runtimePackages 'torchaudio/__init__.py'
        $confirm = {
            param($unit)
            (Test-Path -LiteralPath $unit.PackagesDir -PathType Container) -and
            (Test-Path -LiteralPath (Join-Path $unit.PackagesDir 'torch/__init__.py') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $unit.PackagesDir 'torchaudio/__init__.py') -PathType Leaf)
        }
    } else {
        # worker-source runs last and writes protocol.py; packages must also be non-empty, so a
        # half-built runtime can never be adopted.
        $sentinel = Join-Path $runtimeWorkers 'protocol.py'
        $confirm = {
            param($unit)
            (Test-Path -LiteralPath $unit.PackagesDir -PathType Container) -and
            (@(Get-ChildItem -LiteralPath $unit.PackagesDir -Force -ErrorAction SilentlyContinue |
                    Select-Object -First 1).Count -gt 0)
        }
    }
    $units.Add([pscustomobject]@{
            Id          = "runtime-$specId"
            Sentinel    = $sentinel
            PackagesDir = $runtimePackages
            Confirm     = $confirm
            Action      = { param($spec) Install-WorkerRuntimeUnit -Repo $repo -Paths $paths -SpecId $spec }
            Unit        = $specId
            InputHash   = Get-FetchRuntimeHash -RepoPath $repo -Spec $spec
        })
}

$modelsSignature = ((@(Get-WorkerBookNlpModels) -join "`n") + "`n" +
    (ConvertTo-FetchCanonicalText @(Get-WorkerModelSnapshots)))
$units.Add([pscustomobject]@{
        Id        = 'models'
        # config.cfg is the last file validated after the spaCy model extraction and flatten.
        Sentinel  = Join-Path $paths.CacheWorker 'models/spacy/en_core_web_sm/config.cfg'
        Action    = { param($unused) Install-WorkerModelsUnit -Paths $paths }
        Unit      = $null
        InputHash = Get-FetchTextHash -Text $modelsSignature
    })

$ffmpegManifest = Join-Path $repo 'build/ffmpeg-manifest.json'
$ffmpegPin = Get-Content -LiteralPath $ffmpegManifest -Raw | ConvertFrom-Json
$ffmpegLastTool = [string](@($ffmpegPin.tools)[-1].name)
$units.Add([pscustomobject]@{
        Id        = 'ffmpeg'
        Sentinel  = Join-Path $paths.CacheVendor "ffmpeg/bin/$ffmpegLastTool"
        Action    = { param($unused) Install-FfmpegUnit -Paths $paths }
        Unit      = $null
        InputHash = Get-FetchFileHash -Path $ffmpegManifest
    })

# Sentinel adoption proves only that a nested converter exists. Install-CalibreUnit verifies the
# official MSI hash; an adopted tree carries no version or hash claim in its marker.
$calibreManifest = Join-Path $repo 'build/calibre-manifest.json'
$units.Add([pscustomobject]@{
        Id        = 'calibre'
        Sentinel  = Join-Path $paths.CacheVendor 'calibre/PFiles64/Calibre2/ebook-convert.exe'
        Action    = { param($unused) Install-CalibreUnit -Paths $paths }
        Unit      = $null
        InputHash = Get-FetchFileHash -Path $calibreManifest
    })

$phononManifest = Join-Path $repo 'build/phonon-manifest.json'
$phononPin = Get-Content -LiteralPath $phononManifest -Raw | ConvertFrom-Json
$phononManifestHash = Get-FetchFileHash -Path $phononManifest
foreach ($component in @('cpu', 'cuda')) {
    $componentPin = @($phononPin.components | Where-Object { [string]$_.id -eq $component }) | Select-Object -First 1
    if (-not $componentPin) { throw "phonon manifest pins no component '$component'." }
    $lastVoice = @($componentPin.catalog.voices)[-1]
    $lastVoiceFile = [System.IO.Path]::GetFileName([string]$lastVoice.filename)
    $units.Add([pscustomobject]@{
            Id        = "phonon-$component"
            # The last voice is the final file Install-PhononUnit writes before swapping the tree.
            Sentinel  = Join-Path $paths.CacheVendor "$component/$($componentPin.catalog.directory)/$lastVoiceFile"
            Action    = { param($name) Install-PhononUnit -Paths $paths -Component $name }
            Unit      = $component
            InputHash = $phononManifestHash
        })
}

function Test-FetchUnitReady {
    param([Parameter(Mandatory = $true)] $Unit)

    if (-not (Test-Path -LiteralPath $Unit.Sentinel)) { return $false }
    if ($Unit.PSObject.Properties['Confirm'] -and $Unit.Confirm) {
        return [bool](& $Unit.Confirm $Unit)
    }
    return $true
}

foreach ($unit in $units) {
    Write-Host "==> $($unit.Id)"
    $marker = Join-Path $state "$($unit.Id).ready"
    $ready = Get-BuildReady -Path $marker
    $materialized = Test-FetchUnitReady -Unit $unit

    if (-not $Force) {
        if ($ready -and ([string]$ready.inputHash -eq [string]$unit.InputHash) -and $materialized) {
            Write-Host '    ready; skipping'
            continue
        }
        if (-not $ready -and $materialized) {
            Set-BuildReady -Path $marker -Content ([ordered]@{
                    time      = [DateTime]::UtcNow.ToString('o')
                    inputHash = $unit.InputHash
                })
            Write-Host '    adopting the existing cache'
            continue
        }
    }

    & $unit.Action $unit.Unit

    Set-BuildReady -Path $marker -Content ([ordered]@{
            time      = [DateTime]::UtcNow.ToString('o')
            inputHash = $unit.InputHash
        })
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
