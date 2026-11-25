<#
.SYNOPSIS
    Links the cache's large trees into .work/portable/StoneText-win-x64 and publishes.

.DESCRIPTION
    The target folder name is fixed and carries no version. A marker beside the bundle records the
    newest write time under workers/, the newest pin-file write time, and the cache generation.
    When the marker matches all three and the target exists, the bundle is up to date: nothing is
    relinked and only Publish runs. The application version is not an input, so a version-only
    change republishes over the existing bundle without rebuilding the trees.

    Otherwise .work/portable is wiped with one robocopy /MIR pass, the target is recreated, the
    worker runtime and models trees are hard-linked from the cache, the worker sources and the
    FFmpeg, the complete Calibre tree with its license and notice, and the Phonon trees are copied
    in, the worker manifest is copied to the bundle root, an empty data folder is created, and the
    marker is written before Publish runs. On both paths a present repo-root .env is copied to the
    bundle root, replacing any existing copy; an absent .env skips silently and leaves the target untouched.

    Assemble plus Publish share one twenty-minute wall-clock budget; the remaining seconds are
    handed to Publish as its child deadline.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Assemble.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/CalibreBundle.ps1')

$started = [DateTime]::UtcNow
$paths = Initialize-BuildEnv -EntryPoint 'assemble'
$repo = $paths.Repo

$runtimeRoot = Join-Path $paths.CacheWorker 'runtime'
if (-not (Test-Path -LiteralPath $runtimeRoot -PathType Container)) {
    throw 'cache is not ready - run build/Invoke-Fetch.ps1'
}

$target = Join-Path $paths.Portable $script:BuildPortableFolder
$marker = Join-Path $paths.PortableState "$($script:BuildPortableFolder).ready"

# The newest LastWriteTimeUtc of an existing file set, or $null when none exists.
function Get-NewestWriteTime {
    param([string[]]$Path)

    $newest = $null
    foreach ($candidate in $Path) {
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        $time = (Get-Item -LiteralPath $candidate).LastWriteTimeUtc
        if ($null -eq $newest -or $time -gt $newest) { $newest = $time }
    }
    return $newest
}

# A marker stamp may come back from ConvertFrom-Json as a DateTime; both sides are normalized to
# the one ISO-8601 UTC form the marker is written with.
function Format-BuildStamp {
    param($Time)

    if ($null -eq $Time) { return '' }
    if ($Time -is [datetime]) { return $Time.ToUniversalTime().ToString('o') }
    if ($Time -is [string]) {
        if (-not $Time) { return '' }
        $parsed = [datetime]::MinValue
        if ([datetime]::TryParse($Time, [System.Globalization.CultureInfo]::InvariantCulture,
                [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
            return $parsed.ToUniversalTime().ToString('o')
        }
        return $Time
    }
    return [string]$Time
}

$workersRoot = Join-Path $repo 'workers'
$workersNewest = $null
if (Test-Path -LiteralPath $workersRoot) {
    $workersNewest = (Get-ChildItem -LiteralPath $workersRoot -Recurse -File -Force |
        Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
}

$pinsNewest = Get-NewestWriteTime -Path @(
    (Join-Path $repo 'build/bundle/worker-install/Pins.ps1'),
    (Join-Path $repo 'build/bundle/WorkerRuntimes.ps1'),
    (Join-Path $repo 'build/ffmpeg-manifest.json'),
    (Join-Path $repo 'build/calibre-manifest.json'),
    (Join-Path $repo 'build/bundle/CalibreBundle.ps1'),
)

$stamps = [ordered]@{
    workers    = Format-BuildStamp $workersNewest
    pins       = Format-BuildStamp $pinsNewest
    generation = Format-BuildStamp (Get-NewestWriteTime -Path @($paths.Generation))
}

$ready = Get-BuildReady -Path $marker
$upToDate = $false
if ($ready -and (Test-Path -LiteralPath $target -PathType Container)) {
    $upToDate = ((Format-BuildStamp $ready.workers) -eq $stamps.workers) -and
        ((Format-BuildStamp $ready.pins) -eq $stamps.pins) -and
        ((Format-BuildStamp $ready.generation) -eq $stamps.generation)
}

if ($upToDate) {
    Write-Host 'portable up to date'
} else {
    Remove-BuildChildren -Root $paths.Portable
    New-Item -ItemType Directory -Force -Path $target | Out-Null

    New-BuildHardLinkTree -Source $runtimeRoot -Destination (Join-Path $target 'runtime')
    New-BuildHardLinkTree -Source (Join-Path $paths.CacheWorker 'models') -Destination (Join-Path $target 'models')

    Copy-WorkerSources -Repo $repo -Destination $target | Out-Null
    Copy-FfmpegTree -Paths $paths -Destination $target | Out-Null
    Copy-PhononTree -Paths $paths -Component 'cpu' -Destination $target | Out-Null
    Copy-PhononTree -Paths $paths -Component 'cuda' -Destination $target | Out-Null
    Copy-CalibreTree -Paths $paths -Destination $target | Out-Null

    Copy-Item -LiteralPath (Join-Path $paths.CacheWorker 'worker-manifest.json') `
        -Destination (Join-Path $target 'worker-manifest.json') -Force

    New-Item -ItemType Directory -Force -Path (Join-Path $target 'data') | Out-Null

    Set-BuildReady -Path $marker -Content ([ordered]@{
            time       = [DateTime]::UtcNow.ToString('o')
            workers    = $stamps.workers
            pins       = $stamps.pins
            generation = $stamps.generation
        })
}

# The provider env is local-only: a present repo-root file replaces the bundle-root copy in
# place, while an absent one leaves any existing copy untouched.
$providerEnv = Join-Path $repo '.env'
if (Test-Path -LiteralPath $providerEnv -PathType Leaf) {
    Copy-Item -LiteralPath $providerEnv -Destination (Join-Path $target '.env') -Force
}

$remaining = [int][Math]::Floor(($started.AddSeconds($script:BuildAssembleBudgetSeconds) - [DateTime]::UtcNow).TotalSeconds)
if ($remaining -lt 1) {
    throw ("ASSEMBLE EXPIRED: the {0} s wall-clock budget was gone before publish; no bundle was published." -f
        $script:BuildAssembleBudgetSeconds)
}

& (Join-Path $PSScriptRoot 'Invoke-Publish.ps1') -DeadlineSeconds $remaining

if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) {
    throw "assemble wrote no marker at $marker."
}
