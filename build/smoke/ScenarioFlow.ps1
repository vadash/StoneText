<#
.SYNOPSIS
    Flow helpers shared by the scenario registry and every scenario record: the load-time
    part-list validation and the per-phase dispatcher.

.DESCRIPTION
    Plain dot-sourced part: it defines functions and file-scoped paths and emits nothing at
    load. `build/smoke/ScenarioRegistry.ps1` dot-sources it before any record runs, so a record
    loaded with `&` can still call both functions from the registry's scope.
#>

# Unqualified on purpose: a record runs as its own script scope via `&`, so `$script:` inside a
# helper called from it rebinds to that empty scope. These resolve through the caller chain to
# the scope this file was dot-sourced into, which is where the registry keeps them.
$SmokeFlowDirectory = Join-Path $PSScriptRoot 'flows'
$SmokeBuildPartsPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'core/BuildParts.ps1'

<#
.SYNOPSIS
    Validates a scenario's conventional flow parts at registry load; emits nothing.

.PARAMETER Name
    Scenario name; its parts live under <Directory>/<Name>.

.PARAMETER Directory
    Flow root holding the scenario directories; defaults to build/smoke/flows.
#>
function Assert-SmokeFlowParts {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [string]$Directory = $SmokeFlowDirectory
    )
    if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) { . $SmokeBuildPartsPath }
    $null = Get-BuildPartPath -Directory (Join-Path $Directory $Name) -Name @('Prepare.ps1', 'ParentFlow.ps1', 'WorkerFlow.ps1')
}

<#
.SYNOPSIS
    Dot-sources the part per call because the record's scope is gone by phase time, runs the
    phase against it, and returns the phase's output.
#>
function Invoke-SmokeFlowPhase {
    param([Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [ValidateSet('Prepare', 'ParentFlow', 'WorkerFlow')] [string]$Phase,
        $Smoke, $Fixture, $Worker)
    . (Join-Path (Join-Path $SmokeFlowDirectory $Name) "$Phase.ps1")
    $entry = "Invoke-$Name$Phase"
    if ($Phase -eq 'Prepare') { return (& $entry $Smoke) }
    if ($Phase -eq 'ParentFlow') { return (& $entry $Smoke $Fixture) }
    return (& $entry $Worker)
}

<#
.SYNOPSIS
    Proves both flow-part refusals reachable through Assert-SmokeFlowParts, once each.

.DESCRIPTION
    Builds a synthetic flows root under TempDir: a scenario directory missing WorkerFlow.ps1
    and one carrying an extra unlisted script. The first must name the missing part and the
    second the unlisted file. The registry asserts every real record on load, so these are the
    refusals that would otherwise never be exercised.

.PARAMETER TempDir
    Scratch directory; the synthetic flows root is created and removed beneath it.
#>
function Invoke-SmokeFlowPartsSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir ('smoke-flow-parts-' + [guid]::NewGuid().ToString('N'))
    $missing = Join-Path $root 'MissingPart'
    $extra = Join-Path $root 'ExtraFile'
    $null = New-Item -ItemType Directory -Path $missing, $extra -Force
    try {
        foreach ($part in @('Prepare.ps1', 'ParentFlow.ps1', 'WorkerFlow.ps1')) {
            Set-Content -LiteralPath (Join-Path $missing $part) -Value '# smoke flow part fixture' -Encoding utf8
            Set-Content -LiteralPath (Join-Path $extra $part) -Value '# smoke flow part fixture' -Encoding utf8
        }
        Remove-Item -LiteralPath (Join-Path $missing 'WorkerFlow.ps1')
        Set-Content -LiteralPath (Join-Path $extra 'Stray.ps1') -Value '# unlisted smoke flow part' -Encoding utf8

        $missingMessage = ''
        try { $null = Assert-SmokeFlowParts -Name 'MissingPart' -Directory $root }
        catch { $missingMessage = [string]$_.Exception.Message }
        if ($missingMessage -notmatch "Build part 'WorkerFlow\.ps1' is listed for .*MissingPart but does not exist") {
            throw "Smoke flow parts self-test: a missing part was not refused by name: $missingMessage"
        }

        $extraMessage = ''
        try { $null = Assert-SmokeFlowParts -Name 'ExtraFile' -Directory $root }
        catch { $extraMessage = [string]$_.Exception.Message }
        if ($extraMessage -notmatch "Build part file 'Stray\.ps1' exists in .*ExtraFile but is not in its list") {
            throw "Smoke flow parts self-test: an unlisted file was not refused by name: $extraMessage"
        }

        Write-Host 'Smoke flow parts self-test passed: a missing part and an unlisted file each refused by name through Assert-SmokeFlowParts.'
    } finally {
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}
