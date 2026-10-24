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
    return ,(New-Object System.Collections.Generic.List[object])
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
    return ,$names
}

<#
.SYNOPSIS
    Writes the evidence document: ordered ok, optional error, then steps.

.PARAMETER Ok
    Success verdict written as the first field; defaults to $true.

.PARAMETER Error
    Failure text; written between ok and steps only when non-empty.
#>
function Write-EvidenceDocument {
    param($Path, $Steps, [bool]$Ok = $true, [string]$Error)
    $errorText = $Error
    $document = [ordered]@{ ok = [bool]$Ok }
    if (-not [string]::IsNullOrEmpty($errorText)) { $document['error'] = $errorText }
    $document['steps'] = @($Steps | ForEach-Object { $_ })
    $document | ConvertTo-Json -Depth 10 | Set-Content -Path $Path -Encoding UTF8
}

<#
.SYNOPSIS
    Proves the recorder contract without launching the app.

.PARAMETER TempDir
    Scratch directory for the probe documents; created when missing.
#>
function Invoke-EvidenceRecorderSelfTest {
    param([string]$TempDir)
    $prefix = 'Evidence recorder self-test:'
    if ([string]::IsNullOrWhiteSpace($TempDir)) {
        throw "$prefix -TempDir is required."
    }
    $probeDir = Join-Path $TempDir 'evidence-recorder'
    New-Item -ItemType Directory -Force -Path $probeDir | Out-Null

    # --- add and payload readback ---
    $steps = New-EvidenceStepList
    if ($null -eq $steps) { throw "$prefix New-EvidenceStepList returned null." }
    if ($steps -isnot [System.Collections.Generic.List[object]]) {
        throw "$prefix New-EvidenceStepList returned $($steps.GetType().FullName), not List[object]."
    }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'first'; value = 1 }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'second'; value = @{ nested = 'x' } }
    if ($steps.Count -ne 2) {
        throw "$prefix expected 2 recorded steps, found $($steps.Count)."
    }
    $first = Get-EvidenceStep -Steps $steps -Name 'first'
    if ([int]$first.value -ne 1) {
        throw "$prefix read back step 'first' with value '$($first.value)', expected 1."
    }
    $second = Get-EvidenceStep -Steps $steps -Name 'SECOND'
    if ([string]$second.value.nested -ne 'x') {
        throw "$prefix case-insensitive read did not return step 'second'."
    }
    $names = Get-EvidenceStepNames -Steps $steps
    if (($names -join ',') -ne 'first,second') {
        throw "$prefix recorded names were '$($names -join ',')', expected 'first,second'."
    }
    $emptyNames = Get-EvidenceStepNames -Steps (New-EvidenceStepList)
    if ($null -eq $emptyNames) { throw "$prefix an empty list returned null names instead of an empty array." }
    if ($emptyNames.Count -ne 0) { throw "$prefix an empty list returned $($emptyNames.Count) names." }

    # --- duplicate add fails loudly and leaves the list untouched ---
    $before = $steps.Count
    $duplicateMessage = $null
    try { Add-EvidenceStep -Steps $steps -Step @{ step = 'FIRST' } } catch { $duplicateMessage = $_.Exception.Message }
    if ($null -eq $duplicateMessage) { throw "$prefix duplicate step 'FIRST' did not throw." }
    if ($duplicateMessage -notlike '*already recorded*' -or $duplicateMessage -notlike '*FIRST*') {
        throw "$prefix duplicate failure did not name the step: $duplicateMessage"
    }
    if ($steps.Count -ne $before) {
        throw "$prefix duplicate failure changed the step count from $before to $($steps.Count)."
    }

    # --- missing read names the request and the recorded steps ---
    $missingMessage = $null
    try { Get-EvidenceStep -Steps $steps -Name 'absent-step' } catch { $missingMessage = $_.Exception.Message }
    if ($null -eq $missingMessage) { throw "$prefix reading 'absent-step' did not throw." }
    if ($missingMessage -notlike '*absent-step*' -or $missingMessage -notlike '*first*') {
        throw "$prefix missing-step failure did not name the request and a recorded step: $missingMessage"
    }

    # --- successful document: exactly ok and steps, in that order ---
    $documentPath = Join-Path $probeDir 'evidence.json'
    Write-EvidenceDocument -Path $documentPath -Steps $steps
    $document = Get-Content -Path $documentPath -Raw | ConvertFrom-Json
    $fields = @($document.PSObject.Properties.Name)
    if (($fields -join ',') -ne 'ok,steps') {
        throw "$prefix success document fields were '$($fields -join ',')', expected 'ok,steps'."
    }
    if ($document.ok -ne $true) { throw "$prefix success document did not record ok=true." }
    if (@($document.steps).Count -ne 2) {
        throw "$prefix success document carried $(@($document.steps).Count) steps, expected 2."
    }
    $deserialized = Get-EvidenceStep -Steps $document.steps -Name 'second'
    if ([string]$deserialized.value.nested -ne 'x') {
        throw "$prefix read from the deserialized steps did not return the recorded payload."
    }
    $solo = Get-EvidenceStep -Steps $deserialized -Name 'second'
    if (-not [object]::ReferenceEquals($deserialized, $solo)) {
        throw "$prefix a single deserialized step was not accepted as the step source."
    }

    # --- failure document: ok=false, error, steps ---
    $errorPath = Join-Path $probeDir 'evidence-error.json'
    Write-EvidenceDocument -Path $errorPath -Steps $steps -Ok $false -Error 'probe failure'
    $errorDocument = Get-Content -Path $errorPath -Raw | ConvertFrom-Json
    $errorFields = @($errorDocument.PSObject.Properties.Name)
    if (($errorFields -join ',') -ne 'ok,error,steps') {
        throw "$prefix failure document fields were '$($errorFields -join ',')', expected 'ok,error,steps'."
    }
    if ($errorDocument.ok -ne $false) { throw "$prefix failure document did not record ok=false." }
    if ([string]$errorDocument.error -ne 'probe failure') {
        throw "$prefix failure document error text was '$($errorDocument.error)'."
    }
    if (@($errorDocument.steps).Count -ne 2) {
        throw "$prefix failure document carried $(@($errorDocument.steps).Count) steps, expected 2."
    }

    Write-Host "Evidence recorder self-test passed: add/read/names, duplicate rejection, missing rejection, success and failure documents round-tripped."
}
