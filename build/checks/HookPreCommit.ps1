<#
.SYNOPSIS
    Pre-commit gate for StoneText: formats the staged files and refuses the commit on any finding.

.DESCRIPTION
    Installed by build/tools/Set-GitHooks.ps1 as core.hooksPath. It loads build/BuildHarness.ps1 so the
    pinned PSScriptAnalyzer resolves from .work/cache/vendor/pssa and nothing touches a
    machine-wide cache, then:

      1. formats every staged PowerShell file from its index blob and re-stages exactly the
         files the formatter rewrote;
      2. lints the staged PowerShell and refuses on any warning or error;
      3. refuses a staged .cs or .ps1 past the error line threshold.

    It never runs a build: `build/Invoke-Checks.ps1 -Mode Verify` is the full gate, and a hook
    that rebuilds the solution on every commit is a hook people switch off. The .cs half stays
    with `dotnet format` in that gate, because formatting C# needs the SDK's Roslyn workspace and
    a hook that loads it on every commit costs more than it saves.

.EXAMPLE
    The hook, as git invokes it: pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/checks/HookPreCommit.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '../BuildHarness.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'hook'
$repo = $paths.Repo

. (Join-Path $PSScriptRoot 'Hook.ps1')
. (Join-Path $PSScriptRoot 'SourceSize.ps1')
. (Join-Path $PSScriptRoot 'Pssa.ps1')

$staged = @(Get-StagedPath -Repo $repo)
if ($staged.Count -eq 0) { return }

$pssaModule = Join-Path $paths.CacheVendor 'pssa/PSScriptAnalyzer'
if (-not (Test-Path -LiteralPath (Join-Path $pssaModule 'PSScriptAnalyzer.psd1') -PathType Leaf)) {
    throw "The pinned PSScriptAnalyzer is not staged. Run build/Invoke-Checks.ps1 -Mode Verify once, then commit."
}
Import-PssaModule -ModulePath $pssaModule | Out-Null
$settings = Join-Path $PSScriptRoot 'PSScriptAnalyzerSettings.psd1'

$rewritten = Format-StagedPowerShell -Repo $repo -Settings $settings -TempDir $paths.Temp
Assert-StagedPowerShellLint -Repo $repo -Settings $settings -TempDir $paths.Temp
Assert-StagedSourceSize -Repo $repo -TempDir $paths.Temp

if ($rewritten.Count -gt 0) {
    Write-Host ("formatted and re-staged {0} file(s): {1}" -f $rewritten.Count, ($rewritten -join ', '))
}
