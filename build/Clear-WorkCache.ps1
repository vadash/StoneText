<#
.SYNOPSIS
    Fast clear of the build cache root; the scratch root survives.

.DESCRIPTION
    Prints the re-download cost first, then deletes every entry under .work/cache with one
    robocopy /MIR pass from an empty folder. Without -Force it refuses after naming the cost
    and deletes nothing. The target is guarded: it must be the absolute layout root whose leaf
    is 'cache', a strict child of .work, inside this repository, and not a reparse point.

    A later build re-downloads the pinned Python embeddable zip, get-pip, the spaCy model
    wheel, the three BookNLP checkpoints, the six pinned Hugging Face snapshot files, the
    thirteen pinned Edge wheels, the pinned FFmpeg archive, and every pip, NuGet, and Hugging
    Face package again.

.PARAMETER Force
    Confirms the cost named above.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-WorkCache.ps1 -Force
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
Clear-BuildCache -Force:$Force
