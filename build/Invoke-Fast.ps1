<#
.SYNOPSIS
    The fast lane: one Debug build, then the default test tier, inside a fixed wall-clock budget.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, home, and temp variable into
    the repository's two work roots before any child runs, so nothing is written outside .work.
    Every child starts through build/core/ProcessRunner.ps1 with a finite wall-clock deadline and
    kill-on-close job ownership: expiry terminates the whole process tree and is a named failure.
    Run this script from a background or hidden CLI so nothing steals focus.

    The whole invocation is one budget. The remaining seconds are recomputed before each step and
    passed as that step's deadline, so the build and the test can never add up to more than
    -BudgetSeconds. A step that cannot start with at least one second left fails as FAST LANE
    EXPIRED; there is no unbounded form.

    This lane builds and runs the default test tier only. PowerShell formatting, PSSA lint,
    source-size, line-count, and every self-test stay in build/Invoke-Checks.ps1 -Mode Verify. It
    also stages no assets, so it needs a tree that build/Invoke-Build.ps1 already bootstrapped; a
    tree that never was fails with the missing-fixture message it already names.

    Evidence: build and test output, stderr, and fast-results.trx land in .work/scratch/tmp/fast,
    so a fast run never overwrites the Verify evidence under .work/scratch/checks.

.PARAMETER BudgetSeconds
    The whole-run wall-clock budget in seconds. Defaults to 180; the range is fixed at 1..180.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Fast.ps1
#>
[CmdletBinding()]
param(
    # The whole-run wall-clock budget; every step gets only what remains of it.
    [ValidateRange(1, 180)]
    [int]$BudgetSeconds = 180
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'fast'
$repo = $paths.Repo
$temp = $paths.Temp

# One clock for the whole invocation. A step deadline is always what is left of it, never a fresh
# budget, because a fresh budget per step would double the cap.
$start = [DateTime]::UtcNow
$end = $start.AddSeconds($BudgetSeconds)

<#
.SYNOPSIS
    The seconds left in this invocation's budget, or the named refusal when none are left.

.NOTES
    The refusal is thrown here, before the caller binds -DeadlineSeconds, because a zero or
    negative deadline would otherwise surface as a parameter-binding error instead.
#>
function Get-FastLaneRemaining {
    $left = [int][Math]::Floor(($end - [DateTime]::UtcNow).TotalSeconds)
    if ($left -lt 1) {
        throw ("FAST LANE EXPIRED: the {0} s wall-clock budget was gone before the next step; the fast lane reports no result." -f $BudgetSeconds)
    }
    return $left
}

$env:STONETEXT_FFMPEG_DIR = Join-Path $paths.CacheVendor 'ffmpeg/bin'

$remaining = Get-FastLaneRemaining
Invoke-ToolStep -Name 'build' -FilePath 'dotnet' -ArgumentList @(
    'build', (Join-Path $repo 'StoneText.slnx'), '-c', 'Debug') `
    -DeadlineSeconds $remaining -WorkingDirectory $repo `
    -StdoutFile (Join-Path $temp 'build.out') -StderrFile (Join-Path $temp 'build.err') | Out-Null

# --no-build is what makes the single build above the build for the whole lane.
$remaining = Get-FastLaneRemaining
Invoke-ToolStep -Name 'test' -FilePath 'dotnet' -ArgumentList @(
    'test', (Join-Path $repo 'StoneText.slnx'), '-c', 'Debug', '--no-build',
    '--filter', 'Tier!=Slow', '--logger', 'trx;LogFileName=fast-results.trx',
    '--results-directory', $temp) `
    -DeadlineSeconds $remaining -WorkingDirectory $repo `
    -StdoutFile (Join-Path $temp 'test.out') -StderrFile (Join-Path $temp 'test.err') | Out-Null

Write-Host ("Fast lane passed in {0:N1} s of {1} s." -f ([DateTime]::UtcNow - $start).TotalSeconds, $BudgetSeconds)
