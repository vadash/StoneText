<#
.SYNOPSIS
    Assembles the portable bundle under .work/portable from a release, by hard link.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's work roots before any child runs, and gives this entry point its own temp
    directory.

    A release is Publish's staging output and is disposable. This script turns it into the folder
    the user zips and distributes: one folder named for the app version and the runtime identifier,
    where every file is a hard link into the release, so the second tree costs no copy of the bytes
    (ADR-0009 and ADR-0024). Both trees live under .work, so every link is a same-volume link.

    bundle-manifest.json only proves that a publish finished and supplies the app version. Its
    recorded totals are not compared, so a release whose files changed after publish still
    assembles; differing DLL bytes are accepted.

    The bundle owns its config.json. It is copied from the application's shipped sample rather than
    from the release, and the assembly refuses a sample whose data_root is not empty. A smoke run
    rewrites the release copy, so that copy can never reach a user. The data folder ships empty,
    because it holds the installation's state and never the build's.

    The assembly stages the hard-linked tree under this entry point's temp directory, then verifies
    the staged tree against the release measured before linking: the same relative paths and byte
    lengths, with config.json excluded because the bundle replaces it. A mismatch names the
    changed, extra, and missing paths, capped so the message stays readable. Only after that check
    does it clear the whole .work/portable root through the guarded clear and move the staged
    folder into place, so a failed run keeps the previous bundle.

    It never starts the application and never touches the network. Run it from a background or
    hidden console so nothing steals focus. Zip the printed folder yourself; a zip stores one copy
    of the bytes, so the hard links save disk only in place.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Portable.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')

# One walk of a tree by metadata only. config.json is excluded at the root because the bundle
# replaces it, so the file is not part of the release-versus-bundle comparison.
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

# An unnamed byte delta cost several runs, so a mismatch names the paths. The cap keeps the
# message readable when a whole tree differs.
function Format-PortableMismatch {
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

$paths = Initialize-BuildHarness -EntryPoint 'portable'
$repo = $paths.Repo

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

$stagedTree = Invoke-Step 'verify-staged' { Measure-PortableTree -Root $staging }
$mismatch = Format-PortableMismatch -Release $releaseTree -Staged $stagedTree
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
