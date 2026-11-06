<#
.SYNOPSIS
    Builds the application from source and assembles the portable bundle under .work/portable.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's work roots before any child runs, and gives this entry point its own temp
    directory.

    Every run publishes src/StoneText.App into this entry point's temp directory, so an
    application change never needs a full release publish. The release supplies the large staged
    trees (worker runtimes, models, Phonon, FFmpeg) and is hard-linked into the staged bundle;
    those bytes are expensive to copy and do not change for an application-only edit. The app
    files are the one part rebuilt here, so they are copied over the linked tree instead: a link
    into a release that still carries the previous build would ship that build.

    The release must exist and record the source version. It is Publish's staging output and
    stays disposable; this script never rewrites it, so the previous bundle keeps running until
    the new one is complete.

    The bundle owns its config.json. It is copied from the application's shipped sample rather
    than from the release, and the assembly refuses a sample whose data_root is not empty. A
    smoke run rewrites the release copy, so that copy can never reach a user. The data folder
    ships empty, because it holds the installation's state and never the build's.

    Verification compares every large path with the release it was linked from, every app path
    with the fresh publish, and refuses an extra path. Only after that check does it clear the
    whole .work/portable root through the guarded clear and move the staged folder into place, so
    a failed run keeps the previous bundle.

    It never starts the application and never touches the network. Run it from a background or
    hidden console so nothing steals focus. Zip the printed folder yourself; the large trees stay
    hard links, so the second copy costs disk only in place.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Portable.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')

# Top-level directories that belong to the release's large staged trees. Everything else at the
# top level is the application area this script rebuilds.
$script:PortableLargeDirectories = @('runtime', 'models', 'workers', 'data')

# Top-level files the release owns and this script never rebuilds.
$script:PortableBundleFiles = @(
    'config.json', 'worker-manifest.json', 'bundle-manifest.json', 'bundle-manifest.mtimes.json')

# One walk of a tree by metadata only. config.json is excluded at the root because the bundle
# replaces it, so the file is not part of the comparison.
function Measure-PortableTree {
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

# The first path segment, or an empty string for a file at the tree root.
function Get-PortableTopSegment {
    param([Parameter(Mandatory)] [string]$Relative)

    $index = $Relative.IndexOfAny([char[]]@('\', '/'))
    if ($index -lt 0) { return '' }
    return $Relative.Substring(0, $index)
}

# Whether a relative path is an application file this script rebuilds rather than a large tree
# or a bundle-owned file it links from the release.
function Test-PortableAppPath {
    param([Parameter(Mandatory)] [string]$Relative)

    $segment = Get-PortableTopSegment -Relative $Relative
    if (-not $segment) { return $script:PortableBundleFiles -notcontains $Relative }
    return $script:PortableLargeDirectories -notcontains $segment
}

# An unnamed byte delta cost several runs, so a mismatch names the paths. The cap keeps the
# message readable when a whole tree differs.
function Format-PortableMismatch {
    param(
        [Parameter(Mandatory)] $Expected,
        [Parameter(Mandatory)] $Staged,
        [int]$Cap = 10
    )

    $changed = [System.Collections.Generic.List[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    $extra = [System.Collections.Generic.List[string]]::new()
    foreach ($path in $Expected.Lengths.Keys) {
        if (-not $Staged.Lengths.ContainsKey($path)) {
            $missing.Add($path)
        } elseif ($Staged.Lengths[$path] -ne $Expected.Lengths[$path]) {
            $changed.Add(('{0} ({1} bytes expected, {2} bytes in the bundle)' -f
                    $path, $Expected.Lengths[$path], $Staged.Lengths[$path]))
        }
    }
    foreach ($path in $Staged.Lengths.Keys) {
        if (-not $Expected.Lengths.ContainsKey($path)) { $extra.Add($path) }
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

$paths = Initialize-BuildHarness -EntryPoint 'portable'
$repo = $paths.Repo
$temp = $paths.Temp

$publish = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$release = Join-Path $repo $publish.output
$manifestPath = Join-Path $release 'bundle-manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw (('No verified release at {0} (bundle-manifest.json is missing). ' +
            'Run build/Invoke-Checks.ps1 -Mode Publish -Manual first.') -f $release)
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
# Build metadata after '+' names the source revision, not the product, so it never reaches a path.
$manifestVersion = (([string]$manifest.app.version) -split '\+', 2)[0]
if (-not $manifestVersion) {
    throw 'The release records no app version. Set <Version> in Directory.Build.props and re-publish.'
}
# The folder name comes from the source version, never the staged manifest. A stale release
# refuses here and never auto-publishes.
$version = Get-BuildSourceVersion
if ($manifestVersion -ne $version) {
    throw ("release is {0}, source is {1} — run publish" -f $manifestVersion, $version)
}

$folder = 'StoneText-{0}-{1}' -f $version, [string]$publish.runtimeIdentifier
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
$releaseTree = Invoke-Step 'measure-release' { Measure-PortableTree -Root $release }

Invoke-ToolStep -Name 'dotnet-version' -FilePath 'dotnet' -ArgumentList '--version' -DeadlineSeconds 120 `
    -StdoutFile (Join-Path $temp 'dotnet-version.out') | Out-Null
$sdkActual = (Get-Content (Join-Path $temp 'dotnet-version.out') -Raw).Trim()
Assert-BuildSdkVersion -Version $sdkActual -Minimum ([string]$publish.sdkMinVersion) -Context 'Invoke-Portable'
Write-Host "dotnet SDK: $sdkActual"

# The application is the one rebuilt part. Publish before the link so a compile failure costs
# seconds, not the release walk.
$appOutput = Join-Path $temp 'app-publish'
Invoke-Step 'publish-app' {
    if (Test-Path -LiteralPath $appOutput) {
        Remove-Item -LiteralPath $appOutput -Recurse -Force
    }
    New-Item -ItemType Directory -Path $appOutput | Out-Null
    Invoke-ToolStep -Name 'dotnet-publish' -FilePath 'dotnet' -ArgumentList @(
        'publish', (Join-Path $repo 'src/StoneText.App'),
        '-c', $publish.configuration,
        '-r', $publish.runtimeIdentifier,
        '--self-contained', 'true',
        "-p:RuntimeFrameworkVersion=$($publish.runtimeVersion)",
        '-o', $appOutput) -DeadlineSeconds 1800 -WorkingDirectory $repo | Out-Null
    $exe = Join-Path $appOutput 'StoneText.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "the app publish produced no $exe."
    }
}
$appTree = Invoke-Step 'measure-app' { Measure-PortableTree -Root $appOutput }

# The staged tree lives under this entry point's temp directory, outside the portable root, so the
# guarded clear at swap time can never touch it.
$staging = Join-Path $temp $folder
Invoke-Step 'clear-staging' {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
    New-Item -ItemType Directory -Path $staging | Out-Null
}
Invoke-Step 'link-portable' { New-BuildHardLinkTree -Source $release -Destination $staging }

# Replace the linked application area with the fresh publish. Every destination is deleted before
# the copy, so a write can never reach the release through a hard link.
Invoke-Step 'replace-app' {
    $appFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in $appTree.Lengths.Keys) {
        if ($relative -eq 'config.json') { continue }
        [void]$appFiles.Add($relative)
    }
    $appDirectories = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in $appFiles) {
        $segment = Get-PortableTopSegment -Relative $relative
        if ($segment) { [void]$appDirectories.Add($segment) }
    }

    # A file the previous build had and this one does not must not survive as a link.
    foreach ($file in @(Get-ChildItem -LiteralPath $staging -File -Force)) {
        if ($script:PortableBundleFiles -contains $file.Name) { continue }
        if (-not $appFiles.Contains($file.Name)) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
    }
    foreach ($directory in @(Get-ChildItem -LiteralPath $staging -Directory -Force)) {
        if ($script:PortableLargeDirectories -contains $directory.Name) { continue }
        if (-not $appDirectories.Contains($directory.Name)) {
            Remove-Item -LiteralPath $directory.FullName -Recurse -Force
        }
    }

    foreach ($relative in $appFiles) {
        $destination = Join-Path $staging $relative
        if (Test-Path -LiteralPath $destination) {
            Remove-Item -LiteralPath $destination -Force
        }
        $parent = Split-Path -Parent $destination
        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        Copy-Item -LiteralPath (Join-Path $appOutput $relative) -Destination $destination
    }
}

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

# The expected tree is the release minus its application area, plus the fresh publish. The
# release manifest and worker manifest stay as linked.
$expectedLengths = [System.Collections.Generic.Dictionary[string, long]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($path in $releaseTree.Lengths.Keys) {
    if (Test-PortableAppPath -Relative $path) { continue }
    $expectedLengths[$path] = $releaseTree.Lengths[$path]
}
[long]$expectedBytes = 0
foreach ($path in $expectedLengths.Keys) { $expectedBytes += $expectedLengths[$path] }
foreach ($path in $appTree.Lengths.Keys) {
    if ($path -eq 'config.json') { continue }
    if ($expectedLengths.ContainsKey($path)) { $expectedBytes -= $expectedLengths[$path] }
    $expectedLengths[$path] = $appTree.Lengths[$path]
    $expectedBytes += $appTree.Lengths[$path]
}
$expectedTree = [pscustomobject]@{
    Files   = $expectedLengths.Count
    Bytes   = $expectedBytes
    Lengths = $expectedLengths
}

$stagedTree = Invoke-Step 'verify-staged' { Measure-PortableTree -Root $staging }
$mismatch = Format-PortableMismatch -Expected $expectedTree -Staged $stagedTree
if ($mismatch) {
    throw (('the staged bundle does not match the release plus the fresh publish ({0} files / {1} bytes ' +
            'staged, {2} files / {3} bytes expected). {4}') -f
        $stagedTree.Files, $stagedTree.Bytes, $expectedTree.Files, $expectedTree.Bytes, $mismatch)
}

Invoke-Step 'clear-portable' { Remove-BuildChildren -Root $paths.Portable }
if (-not (Test-Path -LiteralPath $portableRoot)) {
    New-Item -ItemType Directory -Force -Path $portableRoot | Out-Null
}
Invoke-Step 'move-portable' { Move-Item -LiteralPath $staging -Destination $target }

Write-Host ("portable bundle: {0}" -f $target)
Write-Host ("{0} files, {1} bytes in {2:N1}s; app rebuilt from source, large trees hard-linked from {3}" -f
    $stagedTree.Files, $stagedTree.Bytes, ((Get-Date) - $started).TotalSeconds, $release)
Write-Host 'zip the folder yourself; the archive stores one copy, so the links save disk only in place'
