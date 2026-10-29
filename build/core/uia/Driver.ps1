<#
.SYNOPSIS
    Creates the per-run driver state: start time, run deadline, poll interval, and targets.

.PARAMETER TimeoutSeconds
    Run deadline length. The deadline is this many seconds after creation and bounds every
    wait that passes TimeoutSeconds 0.

.PARAMETER PollMilliseconds
    Default poll interval for waits that pass PollMilliseconds 0.

.PARAMETER EvidenceDirectory
    Directory that receives element screenshots.

.PARAMETER ProcessId
    Application process the waits target when a call omits ProcessId.

.PARAMETER Root
    UIA root element. The worker passes AutomationElement::RootElement; the desktop-free
    self-test leaves it empty.

.OUTPUT
    pscustomobject with StartedUtc, DeadlineUtc, PollMilliseconds, EvidenceDirectory,
    ProcessId, and Root.
#>
function New-UiaDriver {
    param(
        [Parameter(Mandatory)]
        [ValidateRange(1, [int]::MaxValue)]
        [int]$TimeoutSeconds,
        [int]$PollMilliseconds = 250,
        [string]$EvidenceDirectory,
        [int]$ProcessId = 0,
        $Root
    )

    $started = [DateTime]::UtcNow
    return [pscustomobject]@{
        StartedUtc        = $started
        DeadlineUtc       = $started.AddSeconds($TimeoutSeconds)
        PollMilliseconds  = $PollMilliseconds
        EvidenceDirectory = $EvidenceDirectory
        ProcessId         = $ProcessId
        Root              = $Root
    }
}

<#
.SYNOPSIS
    Resolves one wait's deadline: the run deadline for 0, otherwise now plus the given seconds.

.NOTES
    A positive value may exceed the run deadline because a few waits intentionally bound
    themselves more tightly than the scenario-wide deadline.
#>
function Get-UiaWaitDeadline {
    param($Driver, [int]$TimeoutSeconds)
    if ($TimeoutSeconds -lt 0) {
        throw "UIA wait timeout must not be negative (got $TimeoutSeconds)."
    }
    if ($TimeoutSeconds -eq 0) { return [datetime]$Driver.DeadlineUtc }
    return [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
}

<#
.SYNOPSIS
    Builds the timeout message: what was awaited, how long it took, and the last state seen.
#>
function Format-UiaTimeout {
    param(
        [Parameter(Mandatory)] [string]$Description,
        [Parameter(Mandatory)] [double]$Elapsed,
        [Parameter(Mandatory)] [string]$LastState
    )
    return [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        'UIA wait timed out after {0:0.0}s waiting for {1}. Last observed state: {2}',
        $Elapsed, $Description, $LastState)
}

<#
.SYNOPSIS
    Renders an observed probe value as one line of timeout evidence.

.NOTES
    The UIA element check compares the runtime type name, never the type literal, so this
    function stays callable from the desktop-free self-test.
#>
function Format-UiaObserved {
    param($Value)
    if ($null -eq $Value) { return 'nothing observed' }
    if ($Value -is [bool]) {
        if ($Value) { return 'True' }
        return 'False'
    }
    if ($Value -is [array]) {
        if ($Value.Count -eq 0) { return 'empty set' }
        return (@($Value | ForEach-Object { [string]$_ }) -join ', ')
    }
    if ($Value.GetType().FullName -eq 'System.Windows.Automation.AutomationElement') {
        return Get-UiaElementState -Element $Value
    }
    return [string]$Value
}
