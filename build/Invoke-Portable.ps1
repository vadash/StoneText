<#
.SYNOPSIS
    Assembles the portable bundle under .work/portable from a verified release, by hard link.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's work roots before any child runs, and gives this entry point its own temp
    directory.

    A release is Publish's staging output and is disposable. This script turns it into the folder
    the user zips and distributes: one folder named for the app version and the runtime identifier,
    where every file is a hard link into the release, so the second tree costs no copy of the bytes
    (ADR-0009 and ADR-0015). Both trees live under .work, so every link is a same-volume link.

    The release must carry bundle-manifest.json, which Publish writes from the release's own bytes
    and verifies before it exits. This script does not re-hash those bytes; it proves that the
    release still holds exactly the files and bytes the manifest recorded, then that the portable
    tree holds exactly the same set. A re-hash would re-prove Publish's job and costs five minutes
    on this repository's disk.

    It wipes the target version folder first, so a rerun rebuilds instead of merging, and leaves
    another version's folder untouched. It never starts the application and never touches the
    network.

    Run it from a background or hidden console so nothing steals focus. Zip the printed folder
    yourself; a zip stores one copy of the bytes, so the hard links save disk only in place.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Portable.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')

# One walk of a tree, by metadata only: the totals a manifest records are counts and lengths.
function Measure-PortableTree {
    param([Parameter(Mandatory)] [string]$Root)

    $files = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force)
    [pscustomobject]@{
        Files = $files.Count
        Bytes = [long](($files | Measure-Object -Property Length -Sum).Sum)
    }
}

# A release that outgrew its manifest usually outgrew it by bytecode: a Python launch that imports
# from the release without -B writes __pycache__ beside the vendored packages.
function Get-BytecodeCacheCensus {
    param([Parameter(Mandatory)] [string]$Root)

    $files = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force -Filter '*.pyc')
    [pscustomobject]@{
        Files = $files.Count
        Bytes = [long](($files | Measure-Object -Property Length -Sum).Sum)
    }
}

$paths = Initialize-BuildHarness -EntryPoint 'portable'
$repo = $paths.Repo

$publish = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$release = Join-Path $repo $publish.output
$manifestPath = Join-Path $release 'bundle-manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw (('No verified release at {0} (bundle-manifest.json is missing). ' +
            'Run build/Invoke-Checks.ps1 -Mode Publish first.') -f $release)
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
# Build metadata after '+' names the source revision, not the product, so it never reaches a path.
$version = (([string]$manifest.app.version) -split '\+', 2)[0]
if (-not $version) {
    throw 'The release records no app version. Set <Version> in Directory.Build.props and re-publish.'
}

$folder = 'StoneText-{0}-{1}' -f $version, [string]$publish.runtimeIdentifier
# The clear step deletes the target recursively and the folder name comes from the manifest, so a
# version that names a path instead of one segment is refused here rather than resolved.
$portableRoot = [System.IO.Path]::GetFullPath($paths.Portable).TrimEnd('\')
if ($folder -match '[\\/]') {
    throw "the release records version '$version', which cannot name one portable folder."
}
$target = [System.IO.Path]::GetFullPath((Join-Path $portableRoot $folder))
if ([System.IO.Path]::GetDirectoryName($target) -ne $portableRoot) {
    throw "the portable target '$target' is not a direct child of $portableRoot."
}
# The manifest cannot record itself, so it is the one file outside the recorded totals.
$expectedFiles = [int]$manifest.bundle.total_files + 1
$expectedBytes = [long]$manifest.bundle.total_bytes + [long](Get-Item -LiteralPath $manifestPath).Length

$releaseTree = Invoke-Step 'measure-release' { Measure-PortableTree -Root $release }
if ($releaseTree.Files -ne $expectedFiles -or $releaseTree.Bytes -ne $expectedBytes) {
    $bytecode = Get-BytecodeCacheCensus -Root $release
    $detail = ''
    if ($bytecode.Files -gt 0) {
        $detail = (' It holds {0} .pyc files / {1} bytes that publish never recorded: a Python ' +
            'launch wrote bytecode into the release. Delete its __pycache__ folders, or re-publish.') -f
        $bytecode.Files, $bytecode.Bytes
    }
    throw (('the release holds {0} files / {1} bytes, its manifest records {2} files / {3} bytes ' +
            'plus the manifest itself.{4} Re-publish before assembling a portable bundle.') -f
        $releaseTree.Files, $releaseTree.Bytes, $expectedFiles, $expectedBytes, $detail)
}

$started = Get-Date
# Only this version is cleared: a rerun rebuilds instead of merging, and an older version folder
# stays where its author put it.
Invoke-Step 'clear-portable' {
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
Invoke-Step 'link-portable' { New-BuildHardLinkTree -Source $release -Destination $target }

$portableTree = Invoke-Step 'verify-portable' { Measure-PortableTree -Root $target }
if ($portableTree.Files -ne $expectedFiles -or $portableTree.Bytes -ne $expectedBytes) {
    throw (('the portable bundle holds {0} files / {1} bytes, the release manifest records ' +
            '{2} files / {3} bytes. The link pass dropped or added a file.') -f
        $portableTree.Files, $portableTree.Bytes, $expectedFiles, $expectedBytes)
}

Write-Host ("portable bundle: {0}" -f $target)
Write-Host ("{0} files, {1} bytes, hard-linked from {2} in {3:N1}s: the folder copies no bytes" -f
    $portableTree.Files, $portableTree.Bytes, $release, ((Get-Date) - $started).TotalSeconds)
Write-Host 'zip the folder yourself; the archive stores one copy, so the links save disk only in place'
