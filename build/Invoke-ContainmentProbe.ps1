<#
.SYNOPSIS
    Captures, and then compares, the global machine state a contained publish + relocation must
    leave unchanged.

.DESCRIPTION
    Ticket 27 (spec 15.5 and 16): the containment proof is a before/after comparison of bounded
    global machine state, not an assertion about intent. build/ContainmentProbe.ps1 owns the
    probes and the comparator; this entry point writes the two captures and the verdict.

    Phases:
      Before   writes <Output>/containment-before.json from Get-ContainmentState
      After    writes <Output>/containment-after.json from Get-ContainmentState
      Compare  reads both files, writes <Output>/containment-compare.json, prints the verdict
               line, and exits 1 when the two captures are not identical, so a caller can gate
               on it

    -Output defaults to this entry point's own scratch child (.work/scratch/containment, the
    'containment' entry point Initialized above), so the containment captures never mix with the
    worker-isolation probe output under .work/scratch/probe. Every child this repository starts
    goes through build/ProcessRunner.ps1 with a finite deadline; this entry point starts no child
    at all, because Get-Command performs the same tool-resolution lookup as where.exe in-process.

    THE THREE-COMMAND SEQUENCE this header exists to pin down, run from the repository root
    (clear the run's scratch output first if a previous capture must not be compared against).
    Command 2 is the proof itself: the publish, then the relocation smoke over the published
    folder, which is the pair the containment claim is about.

      1. powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-ContainmentProbe.ps1 -Phase Before
      2. powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Publish
         powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario BundleRelocation
      3. powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-ContainmentProbe.ps1 -Phase Compare

    Compare must report identical=true; it exits 1 otherwise so a shell can gate on it.

    HONEST LIMITS: this is a bounded sample of the global locations a build tool would plausibly
    write - the PATH and registry environment, tool resolution, the global package/cache/toolset
    roots, the AppData top-level folders, and top-level temp executables - compared before and
    after. It is NOT a syscall audit, NOT a filesystem filter, and NOT a Process Monitor trace: a
    write to an arbitrary unprobed path does not appear. See the module help for the per-area
    reasons, including why last-write stamps are context and never a verdict.

.PARAMETER Phase
    Before, After, or Compare.

.PARAMETER Output
    Directory for the capture and compare files. Defaults to the harness's containment scratch
    directory (.work/scratch/containment), inside the scratch root.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-ContainmentProbe.ps1 -Phase Before
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Before', 'After', 'Compare')]
    [string]$Phase,
    [string]$Output
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'ContainmentProbe.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'containment'
if (-not $Output) { $Output = $paths.ScratchContainment }
New-Item -ItemType Directory -Force -Path $Output | Out-Null

$beforePath = Join-Path $Output 'containment-before.json'
$afterPath = Join-Path $Output 'containment-after.json'
$comparePath = Join-Path $Output 'containment-compare.json'
$utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false

function Write-ContainmentCaptureFile {
    # A capture nobody can reload is not evidence, so the file is parsed back and the schema
    # version re-checked before the run is allowed to continue.
    param([Parameter(Mandatory)] [string]$Path)
    $state = Get-ContainmentState -Repo $paths.Repo
    [System.IO.File]::WriteAllText($Path, ($state | ConvertTo-Json -Depth 10), $utf8)
    $reloaded = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ([int]$reloaded.schema_version -ne $script:ContainmentSchemaVersion) {
        throw ("the written containment capture $Path reads back schema_version " +
            "$($reloaded.schema_version), expected $($script:ContainmentSchemaVersion).")
    }
    return $reloaded
}

switch ($Phase) {
    'Before' {
        $state = Write-ContainmentCaptureFile -Path $beforePath
        $environmentCount = @($state.environment).Count
        $rootCount = @($state.globalRoots).Count
        Write-Host ('containment before: {0} environment records, {1} global roots, {2} registry values, {3} temp roots -> {4}' -f
            $environmentCount, $rootCount, @($state.registry.values).Count, @($state.tempExecutables).Count, $beforePath)
        Write-Host 'The sampled global state is recorded; run the publish and the relocation smoke, then -Phase Compare.'
    }
    'After' {
        if (-not (Test-Path -LiteralPath $beforePath -PathType Leaf)) {
            throw "no before capture at $beforePath; run -Phase Before first so the two captures describe the same run."
        }
        $state = Write-ContainmentCaptureFile -Path $afterPath
        Write-Host ('containment after: {0} environment records, {1} global roots, {2} registry values, {3} temp roots -> {4}' -f
            @($state.environment).Count, @($state.globalRoots).Count, @($state.registry.values).Count,
            @($state.tempExecutables).Count, $afterPath)
        Write-Host 'Run -Phase Compare to name every difference.'
    }
    'Compare' {
        foreach ($path in @($beforePath, $afterPath)) {
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
                throw "no capture at $path; run -Phase Before and -Phase After before -Phase Compare."
            }
        }
        $before = Get-Content -LiteralPath $beforePath -Raw | ConvertFrom-Json
        $after = Get-Content -LiteralPath $afterPath -Raw | ConvertFrom-Json
        $result = Compare-ContainmentState -Before $before -After $after -AllowedRoots @($paths.Work)
        [System.IO.File]::WriteAllText($comparePath, ($result | ConvertTo-Json -Depth 8), $utf8)

        Write-Host ('containment compare: before {0} -> after {1}' -f $before.captured_utc, $after.captured_utc)
        Write-Host ('areas checked ({0}): {1}' -f @($result.checked).Count, (@($result.checked) -join ', '))
        if ([bool]$result.identical) {
            Write-Host ('containment verdict: identical - no sampled global machine state changed outside {0}' -f ($result.allowed_roots -join ', '))
            Write-Host "compare record: $comparePath"
            exit 0
        }
        foreach ($difference in @($result.differences)) {
            Write-Host ("containment difference [{0}] {1}" -f $difference.area, $difference.detail)
        }
        Write-Host ('containment verdict: {0} difference(s) - sampled global machine state changed during the run' -f @($result.differences).Count)
        Write-Host "compare record: $comparePath"
        exit 1
    }
}
