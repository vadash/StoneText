<#
.SYNOPSIS
    Fast clear of the build scratch root; -Force also clears the cache root.

.DESCRIPTION
    Loads build/BuildHarness.ps1 and calls Clear-BuildScratch. By default only the scratch root
    ($repo/.work/scratch) is cleared: checks, release, worker-bundle, smoke, test-run, probe,
    containment, obj, bin, agent, and tmp, together with the portable root ($repo/.work/portable),
    which one publish rebuilds. The cache root ($repo/.work/cache) survives unless -Force is
    given.

    The delete is one robocopy /MIR pass from an empty folder, which is far faster than
    Explorer's delete or Remove-Item on tens of thousands of files. The target is guarded: it
    must be the absolute layout root whose leaf is 'scratch', a strict child of .work, inside
    this repository, and not a reparse point. Anything left behind (an open handle) is a named
    failure listing the leftovers.

    -Force first prints the re-download cost: the pinned Python embeddable zip, get-pip, the
    spaCy model wheel, the three BookNLP checkpoints, the six pinned Hugging Face snapshot
    files, the thirteen pinned Edge wheels, the pinned FFmpeg archive, and every pip, NuGet,
    and Hugging Face package, plus the resolved vendor trees and the build interpreter. It then
    clears the cache root with the same guarded pass, so a later build re-downloads all of it
    and needs network access for several minutes. Without -Force the command refuses after
    naming that cost and deletes nothing.

.PARAMETER Force
    Also clear the cache root. The re-download cost is printed first; the cache clear is refused
    without this switch.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-Work.ps1

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Clear-Work.ps1 -Force
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
Clear-BuildScratch -IncludeCache:$Force -Force:$Force
