<#
.SYNOPSIS
    The test lane: one Debug build, then the default test tier.

.DESCRIPTION
    Builds StoneText.slnx once and runs the tests against that build, so the single build above is
    the build for the whole lane. The default tier excludes Tier=Slow; -Slow runs every test.
    This lane never fetches and never assembles: it needs a tree the build already prepared.
    The lane owns test-run disposal at lane start per ADR-0063 (see docs/agents/build.md).

    STONETEXT_FFMPEG_DIR points at the cached FFmpeg bin folder before dotnet starts, and every
    child runs through build/core/ProcessRunner.ps1 with a finite wall-clock deadline.

.PARAMETER Slow
    Runs every test, including the Tier=Slow set.

.PARAMETER Filter
    A vstest filter expression passed to dotnet test as --filter. Without -Slow it
    narrows the default tier, composing as "(<Filter>)&(Tier!=Slow)"; with -Slow it
    narrows the full suite, passing <Filter> through unchanged so -Slow still means
    every test unless -Filter narrows it.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1
#>
[CmdletBinding()]
param(
    [switch]$Slow,
    [string]$Filter = ''
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')

$paths = Initialize-BuildEnv -EntryPoint 'test'
Remove-BuildChildren -Root (Join-Path $paths.Scratch 'test-run')
Remove-BuildChildren -Root $paths.Temp
Get-ChildItem -Path (Join-Path $paths.Scratch 'bin') -Filter '*_wpftmp' -Directory -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
$repo = $paths.Repo
$solution = Join-Path $repo 'StoneText.slnx'

$env:STONETEXT_FFMPEG_DIR = Join-Path $paths.CacheVendor 'ffmpeg/bin'

Invoke-Child -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug') `
    -WorkingDirectory $repo -DeadlineSeconds 900 | Out-Null

$testArguments = @('test', $solution, '-c', 'Debug', '--no-build')
$narrowing = $Filter.Trim()
if ($narrowing -eq '') {
    if (-not $Slow) {
        $testArguments += @('--filter', 'Tier!=Slow')
    }
} elseif ($Slow) {
    $testArguments += @('--filter', $narrowing)
} else {
    $testArguments += @('--filter', "($narrowing)&(Tier!=Slow)")
}

Invoke-Child -Name 'test' -FilePath 'dotnet' -ArgumentList $testArguments `
    -WorkingDirectory $repo -DeadlineSeconds 1800 | Out-Null

Write-Host 'tests passed.'
