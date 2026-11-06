<#
.SYNOPSIS
    The ship script: publishes the app and assembles the portable bundle from the source version.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's two work roots before any child runs, and gives this entry point its own temp
    directory. Every child starts through build/core/ProcessRunner.ps1 with a finite wall-clock
    deadline and kill-on-close job ownership: expiry terminates the whole process tree and is a
    named failure. Run this script from a background or hidden CLI so nothing steals focus.

    This owns what build/Invoke-Checks.ps1 -Mode Publish and build/Invoke-Portable.ps1 do: the
    self-contained win-x64 publish, worker runtimes, FFmpeg, Phonon, bundle manifest, and the
    hard-link portable assembly. It builds nothing else and verifies nothing else. A publish with
    no source, pin, or model change clears no release and stages no bundle: it re-verifies the
    current release with one size-plus-mtime pass (within 120 seconds wall clock) and then
    assembles the portable bundle, which is untimed.

    The portable folder is named from Directory.Build.props <Version>, never from the staged
    manifest. A release whose manifest version differs from source is stale: ship refuses with
    run-publish and never auto-publishes. It never starts the application; smoke drives the
    shipped app, not the build.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Ship.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerRuntimeRail.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'phonon-cuda/PhononCuda.ps1')
. (Join-Path $PSScriptRoot 'bundle/BundleManifest.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerRuntimes.ps1')

$paths = Initialize-BuildHarness -EntryPoint 'ship'
$repo = $paths.Repo
$work = $paths.Work
$checks = $paths.ScratchChecks
$temp = $paths.Temp

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json

Invoke-ToolStep -Name 'dotnet-version' -FilePath 'dotnet' -ArgumentList '--version' -DeadlineSeconds 120 -StdoutFile (Join-Path $temp 'dotnet-version.out') | Out-Null
$sdkActual = (Get-Content (Join-Path $temp 'dotnet-version.out') -Raw).Trim()
$sdkMinimum = [string]$manifest.sdkMinVersion
Write-Host "dotnet SDK: $sdkActual (accepted 10.x at or above $sdkMinimum)"
Assert-BuildSdkVersion -Version $sdkActual -Minimum $sdkMinimum -Context 'Invoke-Ship'

# The rule every staged link depends on, proven before the first link into the release.
Invoke-Step 'hardlink-selftest' { Invoke-HardLinkSelfTest -TempDir $paths.Temp }
$release = Join-Path $repo $manifest.output
$bundleManifestPath = Join-Path $release 'bundle-manifest.json'

$version = Get-BuildSourceVersion
$manifestVersion = ''
if (Test-Path -LiteralPath $bundleManifestPath -PathType Leaf) {
    $onDisk = Get-Content -LiteralPath $bundleManifestPath -Raw | ConvertFrom-Json
    $manifestVersion = (([string]$onDisk.app.version) -split '\+', 2)[0]
}

if ($manifestVersion -eq $version) {
    Invoke-Step 'fast-verify' {
        $record = Assert-BundleManifest -Release $release -ManifestPath $bundleManifestPath
        Write-Host ('ship verified the unchanged release: {0} files, {1} bytes.' -f $record.bundle.total_files, $record.bundle.total_bytes)
    }
    Invoke-Step 'assert-no-reparse-points' { Assert-BuildNoReparsePoints -Root $release }
} else {
    if ($manifestVersion) {
        throw ("release is {0}, source is {1} — run publish" -f $manifestVersion, $version)
    }

    # Delete-and-replace: the portable bundle links from these bytes, and ADR-0009 permits a link
    # only from a source that is never rewritten in place. Clearing first also means no stale file
    # from an earlier publish can survive into the manifest totals. The trash pass clears the
    # checks temp litter alongside test-run and compiler litter, so repeated publishes stay bounded.
    Invoke-Step 'clear-staging-trash' { Clear-BuildStagingTrash -EntryPoint 'ship' }
    Invoke-Step 'clear-release' { Remove-BuildChildren -Root $paths.ScratchRelease }
    Invoke-ToolStep -Name 'publish' -FilePath 'dotnet' -ArgumentList @(
        'publish', (Join-Path $repo 'src/StoneText.App'),
        '-c', $manifest.configuration,
        '-r', $manifest.runtimeIdentifier,
        '--self-contained', 'true',
        "-p:RuntimeFrameworkVersion=$($manifest.runtimeVersion)",
        '-o', $release) -DeadlineSeconds 1800 -WorkingDirectory $repo
    $exe = Join-Path $release 'StoneText.exe'
    if (-not (Test-Path $exe)) {
        throw "Publish did not produce $exe."
    }

    # --- Worker bundle: the published app must carry its complete offline Python runtime. ---
    $bundle = $paths.ScratchWorkerBundle
    $workerManifestPath = Join-Path $PSScriptRoot 'worker-manifest.json'
    $workerSpecs = @(Get-WorkerRuntimeSpecs)
    $workerManifest = Invoke-Step 'stage-worker-bundle' {
        Publish-WorkerBundleStage -Repo $repo -Release $release -BundleRoot $bundle `
            -ManifestPath $workerManifestPath -Downloads $paths.CacheDownloads -TempDir $temp -WorkRoot $work
    }

    Invoke-Step 'verify-worker-bundle' {
        Assert-WorkerBundlePins -Release $release -Manifest $workerManifest
        Assert-WorkerBundlePackages -Release $release -Manifest $workerManifest -Specs $workerSpecs
    }

    Invoke-Step 'verify-self-contained-runtime' {
        Assert-WorkerBundleSelfContained -Release $release -Manifest $workerManifest -Specs $workerSpecs `
            -BundleRoot $bundle -ManifestPath $workerManifestPath -TempDir $temp `
            -EvidencePath (Join-Path $checks 'worker-bundle-staging.json') -WorkingDirectory $repo
    }

    $ffmpegManifest = Join-Path $PSScriptRoot 'ffmpeg-manifest.json'
    Invoke-Step 'stage-ffmpeg' {
        $record = Publish-FfmpegStage -ManifestPath $ffmpegManifest -Downloads $paths.CacheDownloads `
            -Vendor $paths.CacheVendor -Release $release -TempDir $temp
        $record | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $checks 'ffmpeg-staging.json') -Encoding UTF8
    }
    Invoke-Step 'verify-ffmpeg' {
        Assert-FfmpegStage -ManifestPath $ffmpegManifest -Release $release | Out-Null
    }

    # --- Phonon bundle: the pinned speech runtime, staged and re-verified without network. ---
    $phononManifest = Join-Path $PSScriptRoot 'phonon-manifest.json'
    Invoke-Step 'stage-phonon' {
        $record = Publish-PhononStage -ManifestPath $phononManifest -Downloads $paths.CacheDownloads `
            -Vendor $paths.CacheVendor -Release $release -TempDir $temp
        $record | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $checks 'phonon-staging.json') -Encoding UTF8
    }
    Invoke-Step 'verify-phonon' {
        Assert-PhononStage -ManifestPath $phononManifest -Release $release | Out-Null
    }

    # --- Bundle manifest: record what the assembled release contains, then re-verify it. ---
    # Every hash is computed from the release's own files, so staging drift is recorded as
    # drift rather than laundered through the worker pins. The manifest cannot record itself,
    # so it is excluded from the bundle totals on both sides.
    Invoke-Step 'write-bundle-manifest' {
        $record = Write-BundleManifest -Release $release -PublishManifestPath (Join-Path $PSScriptRoot 'publish.json') `
            -WorkerManifestPath $workerManifestPath -FfmpegManifestPath $ffmpegManifest `
            -PhononManifestPath $phononManifest `
            -OutputPath $bundleManifestPath -SdkVersion $sdkActual
        Write-Host ('bundle manifest: {0} ({1} files, {2} bytes)' -f `
                $bundleManifestPath, $record.bundle.total_files, $record.bundle.total_bytes)
    }
    Invoke-Step 'verify-bundle-manifest' {
        $record = Assert-BundleManifest -Release $release -ManifestPath $bundleManifestPath
        $phononComponents = @($record.phonon.components)
        $phononVoices = 0
        foreach ($component in $phononComponents) { $phononVoices += @($component.catalog.voices).Count }
        $phononIds = ($phononComponents | ForEach-Object { [string]$_.id }) -join ', '
        Write-Host ('bundle manifest verified: {0} files, {1} bytes; runtime {2}; FFmpeg {3}; Phonon components {4} ({5}) with {6} voices; {7} pinned paths' -f `
                $record.bundle.total_files, $record.bundle.total_bytes, $record.sdk.runtime_version_pinned,
            $record.ffmpeg.version, $phononComponents.Count, $phononIds, $phononVoices, $record.pins.count)
    }

    Invoke-Step 'assert-no-reparse-points' { Assert-BuildNoReparsePoints -Root $release }

    Write-Host "Publish complete: $release"
    Write-Host "Exe: $exe"
}

# One walk of a tree by metadata only. config.json is excluded at the root because the bundle
# replaces it, so the file is not part of the release-versus-bundle comparison.
function Measure-ShipPortableTree {
    param([Parameter(Mandatory)] [string]$Root)

    $lengths = [System.Collections.Generic.Dictionary[string, long]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $bytes = [long]0
    foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File -Force) {
        $relative = [System.IO.Path]::GetRelativePath($Root, $file.FullName)
        if ($relative -eq 'config.json') { continue }
        $lengths[$relative] = [long]$file.Length
        $bytes += [long]$file.Length
    }
    [pscustomobject]@{
        Files   = $lengths.Count
        Bytes   = $bytes
        Lengths = $lengths
    }
}

# An unnamed byte delta cost several runs, so a mismatch names the paths. The cap keeps the
# message readable when a whole tree differs.
function Format-ShipPortableMismatch {
    param(
        [Parameter(Mandatory)] $Release,
        [Parameter(Mandatory)] $Staged,
        [int]$Cap = 10
    )

    $changed = [System.Collections.Generic.List[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    $extra = [System.Collections.Generic.List[string]]::new()
    foreach ($path in $Release.Lengths.Keys) {
        if (-not $Staged.Lengths.ContainsKey($path)) {
            $missing.Add($path)
        } elseif ($Staged.Lengths[$path] -ne $Release.Lengths[$path]) {
            $changed.Add(('{0} ({1} bytes in the release, {2} bytes in the bundle)' -f
                    $path, $Release.Lengths[$path], $Staged.Lengths[$path]))
        }
    }
    foreach ($path in $Staged.Lengths.Keys) {
        if (-not $Release.Lengths.ContainsKey($path)) { $extra.Add($path) }
    }

    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($entry in @(
            @{ Name = 'changed'; Items = @($changed | Sort-Object) }
            @{ Name = 'extra'; Items = @($extra | Sort-Object) }
            @{ Name = 'missing'; Items = @($missing | Sort-Object) }
        )) {
        if ($entry.Items.Count -eq 0) { continue }
        $shown = @($entry.Items | Select-Object -First $Cap)
        $more = ''
        if ($entry.Items.Count -gt $Cap) { $more = ' and {0} more' -f ($entry.Items.Count - $Cap) }
        $parts.Add(('{0}: {1}{2}' -f $entry.Name, ($shown -join '; '), $more))
    }
    return ($parts -join '. ')
}

# The folder name comes from the source version, never the staged manifest. A stale release
# refuses here and never auto-publishes.
$version = Get-BuildSourceVersion
$releaseManifest = Get-Content -LiteralPath $bundleManifestPath -Raw | ConvertFrom-Json
$releaseVersion = (([string]$releaseManifest.app.version) -split '\+', 2)[0]
if (-not $releaseVersion) {
    throw 'The release records no app version. Set <Version> in Directory.Build.props and re-publish.'
}
if ($releaseVersion -ne $version) {
    throw ("release is {0}, source is {1} — run publish" -f $releaseVersion, $version)
}

$folder = 'StoneText-{0}-{1}' -f $version, [string]$manifest.runtimeIdentifier
# The clear step deletes every entry under the portable root and the folder name comes from the
# source version, so a version that names a path instead of one segment is refused here.
$portableRoot = [System.IO.Path]::GetFullPath($paths.Portable).TrimEnd('\')
if ($folder -match '[\\/]') {
    throw "the source version '$version' cannot name one portable folder."
}
$target = [System.IO.Path]::GetFullPath((Join-Path $portableRoot $folder))
if ([System.IO.Path]::GetDirectoryName($target) -ne $portableRoot) {
    throw "the portable target '$target' is not a direct child of $portableRoot."
}

$started = Get-Date
$releaseTree = Invoke-Step 'measure-release' { Measure-ShipPortableTree -Root $release }

# The staged tree lives under this entry point's temp directory, outside the portable root, so the
# guarded clear at swap time can never touch it.
$staging = Join-Path $paths.Temp $folder
Invoke-Step 'clear-staging' {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
    New-Item -ItemType Directory -Path $staging | Out-Null
}
Invoke-Step 'link-portable' { New-BuildHardLinkTree -Source $release -Destination $staging }

# config.json is the one bundle file a user edits, so a link would write that edit through to the
# release. The bundle carries the application's shipped sample instead, and the sample must point
# at no data root so the bundle resolves its own data folder.
Invoke-Step 'copy-config' {
    $stagedConfig = Join-Path $staging 'config.json'
    $sampleConfig = Join-Path $repo 'src/StoneText.App/config.json'
    if (-not (Test-Path -LiteralPath $stagedConfig -PathType Leaf)) {
        throw "the release carries no config.json to replace: $stagedConfig"
    }
    Remove-Item -LiteralPath $stagedConfig -Force
    Copy-Item -LiteralPath $sampleConfig -Destination $stagedConfig
    $copied = Get-Item -LiteralPath $stagedConfig
    if ($copied.LinkType -eq 'HardLink') {
        throw "config.json is still a hard link into the release: $stagedConfig"
    }
    $config = Get-Content -LiteralPath $stagedConfig -Raw | ConvertFrom-Json
    if ([string]$config.data_root -ne '') {
        $detail = ("the portable sample {0} sets data_root '{1}'; it must be empty so the bundle " +
            'uses its own data folder.') -f $sampleConfig, $config.data_root
        throw $detail
    }
}

# The data folder belongs to the installation, not the build: ship it empty so the first start
# writes into the bundle and a zip never carries the release's own runs.
Invoke-Step 'clear-data' {
    $dataDir = Join-Path $staging 'data'
    if (Test-Path -LiteralPath $dataDir) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $dataDir | Out-Null
    if (@(Get-ChildItem -LiteralPath $dataDir -Force).Count -ne 0) {
        throw "the portable data folder is not empty: $dataDir"
    }
}

$stagedTree = Invoke-Step 'verify-staged' { Measure-ShipPortableTree -Root $staging }
$mismatch = Format-ShipPortableMismatch -Release $releaseTree -Staged $stagedTree
if ($mismatch) {
    throw (('the staged bundle does not match the release it was linked from ({0} files / {1} bytes ' +
            'staged, {2} files / {3} bytes released). {4}') -f
        $stagedTree.Files, $stagedTree.Bytes, $releaseTree.Files, $releaseTree.Bytes, $mismatch)
}

Invoke-Step 'clear-portable' { Remove-BuildChildren -Root $paths.Portable }
if (-not (Test-Path -LiteralPath $portableRoot)) {
    New-Item -ItemType Directory -Force -Path $portableRoot | Out-Null
}
Invoke-Step 'move-portable' { Move-Item -LiteralPath $staging -Destination $target }

Write-Host ("portable bundle: {0}" -f $target)
Write-Host ("{0} files, {1} bytes, hard-linked from {2} in {3:N1}s; config.json is the shipped sample" -f
    $stagedTree.Files, $stagedTree.Bytes, $release, ((Get-Date) - $started).TotalSeconds)
Write-Host 'zip the folder yourself; the archive stores one copy, so the links save disk only in place'
