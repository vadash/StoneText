<#
.SYNOPSIS
    Fast clear of the build scratch root; the cache root survives.

.DESCRIPTION
    Deletes every entry under .work/scratch with one robocopy /MIR pass from an empty folder,
    which is far faster than Explorer's delete or Remove-Item on tens of thousands of files.
    The target is guarded: it must be the absolute layout root whose leaf is 'scratch', a
    strict child of .work, inside this repository, and not a reparse point. Anything left
    behind (an open handle) is a named failure listing the leftovers.

    The cache root and its downloads, pip/NuGet/Hugging Face caches, vendor trees, and build
    interpreter stay untouched. Use build/Clear-WorkCache.ps1 for those.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-WorkScratch.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
Clear-BuildScratch
