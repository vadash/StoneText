<#
.SYNOPSIS
    One evidence step recorder shared by the desktop smoke's parent and worker processes.

.DESCRIPTION
    The desktop smoke records named observation steps and ships them across a process
    boundary: the worker writes a JSON result file, and the parent reads it back with
    ConvertFrom-Json. Both sides use these helpers, so the step name is checked in exactly
    two places instead of at every inline lookup.

    A duplicate step name in one run is a recorder failure, not a silent last-one-wins
    overwrite: a duplicated name makes the parent's read ambiguous. A missing name is a
    named failure too, listing what was actually recorded.

    The document writer reproduces the worker's result file exactly: {ok, steps} on
    success, {ok, error, steps} on failure, ordered, at depth 10, UTF-8.
#>

<#
.SYNOPSIS
    Creates the empty ordered step list.

.OUTPUT
    [System.Collections.Generic.List[object]] ready for Add-EvidenceStep.
#>
function New-EvidenceStepList {
    # The unary comma keeps the pipeline from enumerating the new list into nothing.
    return , (New-Object System.Collections.Generic.List[object])
}

<#
.SYNOPSIS
    Records one evidence step.

.PARAMETER Steps
    List returned by New-EvidenceStepList.

.PARAMETER Step
    Hashtable carrying a non-empty string 'step' key (the payload is stored as given).

.NOTES
    A duplicate name (case-insensitive) throws before the list is touched, so on failure
    the recorded steps are exactly what they were.
#>
function Add-EvidenceStep {
    param($Steps, $Step)
    if ($null -eq $Steps) {
        throw 'Evidence recorder requires a step list created by New-EvidenceStepList.'
    }
    if ($null -eq $Step) {
        throw "Evidence step payload must carry a non-empty string 'step' key."
    }
    $name = [string]$Step.step
    if ([string]::IsNullOrWhiteSpace($name)) {
        throw "Evidence step payload must carry a non-empty string 'step' key."
    }
    foreach ($existing in $Steps) {
        if ([string]::Equals([string]$existing.step, $name, [System.StringComparison]::OrdinalIgnoreCase)) {
            $names = Get-EvidenceStepNames -Steps $Steps
            throw "Evidence step '$name' was already recorded in this run. Existing steps: $($names -join ', ')"
        }
    }
    $Steps.Add($Step)
}

<#
.SYNOPSIS
    Returns the recorded step with the requested name.

.PARAMETER Steps
    A recorded list, a deserialized PSCustomObject array, or one PSCustomObject.

.PARAMETER Name
    Step name; matched case-insensitively, like the old -eq reads.

.NOTES
    Missing means failure: the message names the request and every recorded step.
#>
function Get-EvidenceStep {
    param($Steps, [string]$Name)
    foreach ($step in $Steps) {
        if ([string]::Equals([string]$step.step, $Name, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $step
        }
    }
    $names = Get-EvidenceStepNames -Steps $Steps
    $listed = $names -join ', '
    if (-not $listed) { $listed = '<none>' }
    throw "Evidence step '$Name' was not recorded. Recorded steps: $listed"
}

<#
.SYNOPSIS
    Returns every recorded step name, in recorded order.

.OUTPUT
    string[]; an empty list yields an empty array, not a failure.
#>
function Get-EvidenceStepNames {
    param($Steps)
    $names = [string[]]@(foreach ($step in $Steps) { [string]$step.step })
    return , $names
}

<#
.SYNOPSIS
    Writes the evidence document: ordered ok, optional error, then steps.

.PARAMETER Ok
    Success verdict written as the first field; defaults to $true.

.PARAMETER ErrorText
    Failure text; written between ok and steps only when non-empty.
#>
function Write-EvidenceDocument {
    param($Path, $Steps, [bool]$Ok = $true, [string]$ErrorText)
    $document = [ordered]@{ ok = [bool]$Ok }
    if (-not [string]::IsNullOrEmpty($ErrorText)) { $document['error'] = $ErrorText }
    $document['steps'] = @($Steps | ForEach-Object { $_ })
    # Pinned LF: ConvertTo-Json emits CRLF on Windows, and committed samples must stay
    # LF-only under .editorconfig; JSON parsing is indifferent to the difference.
    $json = ($document | ConvertTo-Json -Depth 10) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($Path, $json + "`n", [System.Text.UTF8Encoding]::new($false))
}

<#
.SYNOPSIS
    Proves the recorder refuses an ambiguous or unreadable step name; nothing about how the
    document is built.

.PARAMETER TempDir
    Scratch directory for the probe document; created when missing.
#>
function Invoke-EvidenceRecorderSelfTest {
    param([string]$TempDir)
    if ([string]::IsNullOrWhiteSpace($TempDir)) { throw 'Evidence recorder self-test: -TempDir is required.' }
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null

    # A duplicate name makes the parent's read ambiguous, so the recorder refuses it by name.
    $steps = New-EvidenceStepList
    Add-EvidenceStep -Steps $steps -Step @{ step = 'first' }
    $duplicate = ''
    try { Add-EvidenceStep -Steps $steps -Step @{ step = 'FIRST' } } catch { $duplicate = [string]$_.Exception.Message }
    if ($duplicate -notlike '*already recorded*' -or $duplicate -notlike '*FIRST*') {
        throw "Evidence recorder self-test: a duplicate step was not refused by name: '$duplicate'"
    }

    # A step renamed in the document after it was written fails the read and lists what it holds.
    $path = Join-Path $TempDir 'evidence.json'
    Write-EvidenceDocument -Path $path -Steps $steps
    $json = (Get-Content -Path $path -Raw).Replace('"first"', '"renamed"')
    Set-Content -Path $path -Value $json -Encoding UTF8
    $missing = ''
    try { Get-EvidenceStep -Steps (Get-Content -Path $path -Raw | ConvertFrom-Json).steps -Name 'first' } catch { $missing = [string]$_.Exception.Message }
    if ($missing -notlike '*first*' -or $missing -notlike '*renamed*') {
        throw "Evidence recorder self-test: a corrupted document did not fail the read by name: '$missing'"
    }

    Write-Host 'Evidence recorder self-test passed: a duplicate step and a corrupted evidence document are refused by name.'
}
