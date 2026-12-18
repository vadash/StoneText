<#
.SYNOPSIS
    Publishes the application into the portable target Assemble prepared.

.DESCRIPTION
    The target is the fixed .work/portable/StoneText-win-x64 folder, so the application version
    never names it. One dotnet publish writes the self-contained application over the linked
    trees; it fails when the target carries no StoneText.exe afterwards. Assemble calls this on
    both its skip and rebuild paths, and it can be run alone to republish the application into an
    existing bundle.

    After the publish succeeds, the top-level files are compacted with Invoke-BuildCompact
    (-TopLevelOnly) so the app binaries and managed DLLs compress without rescanning the
    hard-linked runtime and model trees, which Fetch already compacted. -NoCompact or
    STONETEXT_NO_COMPACT=1 skips it.

.PARAMETER DeadlineSeconds
    The finite wall-clock deadline for the publish child. Assemble passes what remains of its
    twenty-minute budget; a direct run gets the default.

.PARAMETER NoCompact
    Skips the top-level compaction pass. STONETEXT_NO_COMPACT=1 does the same.

.PARAMETER CompactAlgorithm
    The WOF algorithm passed to compact.exe: xpress4k, xpress8k (default), xpress16k, or lzx.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Publish.ps1
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 3600)]
    [int]$DeadlineSeconds = 1200,
    [switch]$NoCompact,
    [ValidateSet('xpress4k', 'xpress8k', 'xpress16k', 'lzx')]
    [string]$CompactAlgorithm = 'xpress8k'
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')

$paths = Initialize-BuildEnv -EntryPoint 'publish'
$repo = $paths.Repo

$target = Join-Path $paths.Portable $script:BuildPortableFolder
if (-not (Test-Path -LiteralPath $target -PathType Container)) {
    throw "portable target '$target' is missing - run build/Invoke-Assemble.ps1 first."
}

Invoke-Child -Name 'publish' -FilePath 'dotnet' -ArgumentList @(
    'publish', (Join-Path $repo 'src/StoneText.App'), '-c', $script:BuildConfiguration,
    '-r', $script:BuildRuntimeIdentifier, '--self-contained',
    "-p:RuntimeFrameworkVersion=$($script:BuildRuntimeVersion)", '-o', $target
) -WorkingDirectory $repo -DeadlineSeconds $DeadlineSeconds | Out-Null

$exe = Join-Path $target 'StoneText.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "publish produced no $exe."
}
if (-not $NoCompact -and ([string]$env:STONETEXT_NO_COMPACT -ne '1')) {
    Invoke-BuildCompact -Path $target -Algorithm $CompactAlgorithm -TopLevelOnly -DeadlineSeconds 600
}
Write-Host "portable bundle: $target"
