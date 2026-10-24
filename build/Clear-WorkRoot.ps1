<#
.SYNOPSIS
    Deletes the build harness scratch root, and optionally the cache root.

.DESCRIPTION
    Loads build/BuildHarness.ps1 and calls Clear-BuildScratch. By default only the scratch root
    ($repo/.work/scratch) is cleared: checks, release, worker-bundle, smoke, test-run, probe,
    obj, bin, agent, and tmp. The cache root ($repo/.work/cache) survives unless -IncludeCache
    is given.

    -IncludeCache first prints the re-download cost: the pinned Python embeddable zip, get-pip,
    the spaCy model wheel, the three BookNLP checkpoints, the six pinned Hugging Face snapshot
    files, the thirteen pinned Edge wheels, and every pip, NuGet, and Hugging Face package,
    plus the resolved vendor trees and the build interpreter. Clearing the cache therefore
    needs network access and several minutes of rebuild, and it is refused unless -Force
    confirms that cost.

.PARAMETER IncludeCache
    Also clear the cache root. The re-download cost is printed first; without -Force the
    command refuses after naming that cost and deletes nothing.

.PARAMETER Force
    Confirms the cache clear named by -IncludeCache.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-WorkRoot.ps1

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-WorkRoot.ps1 -IncludeCache -Force
#>
[CmdletBinding()]
param(
    [switch]$IncludeCache,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
Clear-BuildScratch -IncludeCache:$IncludeCache -Force:$Force
