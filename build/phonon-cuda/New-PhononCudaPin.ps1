<#
.SYNOPSIS
    Records the CUDA Phonon component built by .github/workflows/phonon-cuda.yml.

.DESCRIPTION
    Runs after the workflow has published the archive: it expands that zip under this entry
    point's own temp directory, hashes the archive and every file the archive root carries,
    composes the cuda component from the cpu component the pin already holds, and appends it.
    The pin is re-validated through Get-PhononPin before the run reports success.

    This script launches nothing, so it needs no deadline; the only work is reading and hashing
    bytes this run already produced, and the workflow owns the build and release that made them.

    A relative -ManifestPath is resolved against the repository root, not the caller's directory,
    because the workflow runs from the checkout root either way.

.PARAMETER Archive
    The published zip: one root folder holding ptts.exe and the CUDA runtime DLLs.

.PARAMETER ArchiveRoot
    The zip's single root folder, recorded as the component's archive_root.

.PARAMETER Url
    The immutable release asset URL the pin records.

.PARAMETER Version
    The component version the archive reports.

.PARAMETER ReportedVersion
    The exact first line 'ptts.exe --version' prints.

.PARAMETER ModelFile
    The weights file name the CUDA build loads.

.PARAMETER ModelBytes
    The weights file's byte count, from the Hub's LFS record.

.PARAMETER ModelSha256
    The weights file's SHA-256, from the Hub's LFS record.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/phonon-cuda/New-PhononCudaPin.ps1 `
        -Archive .\ptts.zip -ArchiveRoot ptts-0.6.0-cuda-sm75-x86_64-pc-windows-msvc `
        -Url https://github.com/vadash/StoneText/releases/download/phonon-cuda-0.6.0-r1/ptts-0.6.0-cuda-sm75-x86_64-pc-windows-msvc.zip `
        -ModelBytes 102823920 -ModelSha256 8a04cf833cfe69b67c2ec968b2d31244655b9accc84ade9c0ebcc176f2074607
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Archive,
    [Parameter(Mandatory)] [string]$ArchiveRoot,
    [Parameter(Mandatory)] [string]$Url,
    [string]$Version = '0.6.0',
    [string]$ReportedVersion = 'ptts 0.6.0',
    [string]$ModelFile = 'model.safetensors',
    [Parameter(Mandatory)] [long]$ModelBytes,
    [Parameter(Mandatory)] [string]$ModelSha256,
    [string]$ManifestPath = 'build/phonon-manifest.json'
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '../BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'PhononCuda.ps1')

# The entry point owns a temp child of its own under the checks root, cleared per run so a
# previous extraction can never stand in for this archive.
$paths = Initialize-BuildHarness -EntryPoint 'checks'
$temp = Join-Path $paths.Temp 'phonon-cuda-pin'
if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
New-Item -ItemType Directory -Force -Path $temp | Out-Null

$archivePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive)
if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
    throw "Phonon cuda archive is missing: $archivePath."
}
if (-not [System.IO.Path]::IsPathRooted($ManifestPath)) {
    $ManifestPath = Join-Path $paths.Repo $ManifestPath
}

Expand-Archive -LiteralPath $archivePath -DestinationPath $temp -Force
$extracted = Join-Path $temp $ArchiveRoot
if (-not (Test-Path -LiteralPath $extracted -PathType Container)) {
    throw "Phonon cuda archive $archivePath does not carry the root folder '$ArchiveRoot'."
}
$records = Get-PhononArchiveRecords -Directory $extracted -ToolName 'ptts.exe'

$pin = Get-PhononPin -ManifestPath $ManifestPath
$cpu = @($pin.components | Where-Object { $_.id -eq 'cpu' })
if ($cpu.Count -ne 1) {
    throw "Phonon manifest $ManifestPath does not carry exactly one cpu component to clone; found $($cpu.Count)."
}

$archiveRecord = [ordered]@{
    sha256           = Get-BuildSha256 -Path $archivePath
    bytes            = [long](Get-Item -LiteralPath $archivePath).Length
    archive_root     = $ArchiveRoot
    url              = $Url
    version          = $Version
    reported_version = $ReportedVersion
}
$modelRecord = [ordered]@{
    name   = $ModelFile
    sha256 = $ModelSha256
    bytes  = $ModelBytes
}
$component = New-PhononCudaComponent -CpuComponent $cpu[0] -Archive $archiveRecord `
    -Tools $records.tools -Libraries $records.libraries -ModelFile $modelRecord
Add-PhononCudaComponent -ManifestPath $ManifestPath -Component $component

Write-Host "Phonon cuda component recorded in $ManifestPath"
Write-Host ($component | ConvertTo-Json -Depth 10)
