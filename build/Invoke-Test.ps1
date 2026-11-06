<#
.SYNOPSIS
    The test lane: one Debug build, then the default test tier.

.DESCRIPTION
    Builds StoneText.slnx once and runs the tests against that build, so the single build above is
    the build for the whole lane. The default tier excludes Tier=Slow; -Slow runs every test.
    This lane never fetches and never assembles: it needs a tree the build already prepared.

    STONETEXT_FFMPEG_DIR points at the cached FFmpeg bin folder before dotnet starts, and every
    child runs through build/core/ProcessRunner.ps1 with a finite wall-clock deadline.

.PARAMETER Slow
    Runs every test, including the Tier=Slow set.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1
#>
[CmdletBinding()]
param(
    [switch]$Slow
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')

$paths = Initialize-BuildEnv -EntryPoint 'test'
$repo = $paths.Repo
$solution = Join-Path $repo 'StoneText.slnx'

$env:STONETEXT_FFMPEG_DIR = Join-Path $paths.CacheVendor 'ffmpeg/bin'

Invoke-Child -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug') `
    -WorkingDirectory $repo -DeadlineSeconds 900 | Out-Null

$testArguments = @('test', $solution, '-c', 'Debug', '--no-build')
if (-not $Slow) {
    $testArguments += @('--filter', 'Tier!=Slow')
}

Invoke-Child -Name 'test' -FilePath 'dotnet' -ArgumentList $testArguments `
    -WorkingDirectory $repo -DeadlineSeconds 1800 | Out-Null

Write-Host 'tests passed.'
