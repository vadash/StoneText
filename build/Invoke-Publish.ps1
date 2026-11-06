<#
.SYNOPSIS
    Publishes the application into the portable target Assemble prepared.

.DESCRIPTION
    The target is derived from the source version and the pinned runtime identifier. One dotnet
    publish writes the self-contained application over the linked trees; it fails when the target
    carries no StoneText.exe afterwards. Assemble calls this on both its skip and rebuild paths,
    and it can be run alone to republish the application into an existing bundle.

.PARAMETER DeadlineSeconds
    The finite wall-clock deadline for the publish child. Assemble passes what remains of its
    twenty-minute budget; a direct run gets the default.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Publish.ps1
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 3600)]
    [int]$DeadlineSeconds = 1200
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')

$paths = Initialize-BuildEnv -EntryPoint 'publish'
$repo = $paths.Repo

$version = Get-BuildSourceVersion
$folder = 'StoneText-{0}-{1}' -f $version, $script:BuildRuntimeIdentifier
$target = Join-Path $paths.Portable $folder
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
Write-Host "portable bundle: $target"
