# A read satisfies when it is neither null, false, nor an empty array. Zero and the empty
# string do satisfy: an exit code or a cleared text is a real observation.
function Test-UiaSatisfied {
    param($Value)
    if ($null -eq $Value) { return $false }
    if ($Value -is [bool]) { return $Value }
    if ($Value -is [array]) { return ($Value.Count -gt 0) }
    return $true
}

function Get-UiaStableKey {
    param($Value, $StableKey)
    if ($StableKey) { return [string](& $StableKey $Value) }
    if ($Value -is [array]) {
        return (@($Value | ForEach-Object { [string]$_ }) -join '|')
    }
    return [string]$Value
}

<#
.SYNOPSIS
    Polls one probe until it observes the requested value, then returns that value.

.PARAMETER Probe
    Read one live observation. The probe runs once before the first sleep.

.PARAMETER StateOf
    Renders the last probe value for a timeout message. Defaults to Format-UiaObserved.

.PARAMETER RequiredReads
    Number of consecutive satisfying reads required. Consecutive reads must also agree on the
    stable key (the value stringified, or -StableKey), so a mid-update sample never counts.

.PARAMETER EachPoll
    Runs after a failed read and before the sleep. An exception aborts the wait with that
    error, which lets a caller fail fast on an unexpected application dialog.

.PARAMETER Optional
    Returns $null instead of throwing when the wait times out.

.OUTPUT
    The first value that satisfied the wait, or $null for an -Optional timeout.
#>
function Wait-UiaCondition {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] [string]$Description,
        [scriptblock]$Probe,
        [scriptblock]$StateOf,
        [int]$TimeoutSeconds = 0,
        [int]$PollMilliseconds = 0,
        [switch]$Optional,
        [int]$RequiredReads = 1,
        [scriptblock]$StableKey,
        [scriptblock]$EachPoll
    )

    if (-not $Probe) { throw 'UIA condition wait needs a probe.' }
    if ($RequiredReads -lt 1) { throw "UIA condition wait needs at least one required read (got $RequiredReads)." }

    $interval = if ($PollMilliseconds -gt 0) { $PollMilliseconds } else { [int]$Driver.PollMilliseconds }
    $deadline = Get-UiaWaitDeadline -Driver $Driver -TimeoutSeconds $TimeoutSeconds
    $started = [DateTime]::UtcNow
    $satisfiedReads = 0
    $stableKeyValue = $null
    $lastValue = $null

    while ($true) {
        $lastValue = & $Probe
        if (Test-UiaSatisfied $lastValue) {
            $key = Get-UiaStableKey -Value $lastValue -StableKey $StableKey
            if ($satisfiedReads -gt 0 -and $key -ne $stableKeyValue) {
                $satisfiedReads = 0
            }
            if ($satisfiedReads -eq 0) { $stableKeyValue = $key }
            $satisfiedReads++
            if ($satisfiedReads -ge $RequiredReads) { return $lastValue }
        } else {
            $satisfiedReads = 0
            if ($EachPoll) { & $EachPoll }
        }

        $now = [DateTime]::UtcNow
        if ($now -ge $deadline) {
            if ($Optional) { return $null }
            $elapsed = ($now - $started).TotalSeconds
            $state = if ($StateOf) { [string](& $StateOf $lastValue) } else { Format-UiaObserved -Value $lastValue }
            throw (Format-UiaTimeout -Description $Description -Elapsed $elapsed -LastState $state)
        }
        Start-Sleep -Milliseconds $interval
    }
}

<#
.SYNOPSIS
    The driver-owned fixed settle delay. Scenario-level settle sleeps live only here.

.PARAMETER Reason
    Call-site label naming what settles; the driver records nothing with it.
#>
function Wait-UiaSettle {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] [ValidateRange(0, [int]::MaxValue)] [int]$Milliseconds,
        [Parameter(Mandatory)] [string]$Reason
    )
    Start-Sleep -Milliseconds $Milliseconds
}
