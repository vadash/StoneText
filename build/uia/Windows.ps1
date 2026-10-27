<#
.SYNOPSIS
    Waits for a top-level window of the process, matched by process id and optional name.
#>
function Wait-UiaWindow {
    param(
        [Parameter(Mandatory)] $Driver,
        [string]$Name,
        [int]$ProcessId = 0,
        [int]$TimeoutSeconds = 0,
        [switch]$Optional
    )

    $targetPid = if ($ProcessId -gt 0) { $ProcessId } else { [int]$Driver.ProcessId }
    if ($targetPid -le 0) { throw 'UIA window wait needs a process id.' }
    $description = if ($Name) {
        "top-level window '$Name' of process $targetPid"
    } else {
        "a top-level window of process $targetPid"
    }
    $pidCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $targetPid)

    return Wait-UiaCondition -Driver $Driver -Description $description -TimeoutSeconds $TimeoutSeconds -Optional:$Optional `
        -Probe {
        $windowCondition = if ($Name) {
            New-Object System.Windows.Automation.AndCondition($pidCondition, (New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)))
        } else { $pidCondition }
        $Driver.Root.FindFirst([System.Windows.Automation.TreeScope]::Children, $windowCondition)
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'window not found' } else { Get-UiaElementState -Element $value }
    }
}

<#
.SYNOPSIS
    Waits for the visible top-level dialog of the process that contains an OK button.
#>
function Wait-UiaDialog {
    param(
        [Parameter(Mandatory)] $Driver,
        [int]$ProcessId = 0,
        [int]$TimeoutSeconds = 0,
        [switch]$Optional
    )

    $targetPid = if ($ProcessId -gt 0) { $ProcessId } else { [int]$Driver.ProcessId }
    if ($targetPid -le 0) { throw 'UIA dialog wait needs a process id.' }
    $description = "a visible dialog with an OK button of process $targetPid"

    return Wait-UiaCondition -Driver $Driver -Description $description -TimeoutSeconds $TimeoutSeconds -Optional:$Optional `
        -Probe {
        $pidCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $targetPid)
        $visibleCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::IsOffscreenProperty, $false)
        $okCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'OK')
        $dialog = $null
        foreach ($candidate in $Driver.Root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCondition)) {
            if (-not ($candidate.FindFirst([System.Windows.Automation.TreeScope]::Children, $visibleCondition))) { continue }
            if ($null -ne $candidate.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $okCondition)) {
                $dialog = $candidate
                break
            }
        }
        $dialog
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'no visible dialog with an OK button' } else { Get-UiaElementState -Element $value }
    }
}

<#
.SYNOPSIS
    Waits until a native window handle no longer names a live window.

.OUTPUT
    $true when closed; $null for an -Optional timeout while it stays open.

.PARAMETER EachPoll
    Runs after a failed probe; used to keep re-clicking a dismiss button while the window closes.
#>
function Wait-UiaWindowClosed {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] [IntPtr]$WindowHandle,
        [string]$Description,
        [int]$TimeoutSeconds = 0,
        [scriptblock]$EachPoll,
        [switch]$Optional
    )

    if (-not $Description) { $Description = ('window handle 0x{0:X} to close' -f $WindowHandle.ToInt64()) }
    return Wait-UiaCondition -Driver $Driver -Description $Description -TimeoutSeconds $TimeoutSeconds -Optional:$Optional `
        -Probe { -not [StoneTextSmoke.DialogNative]::IsWindow($WindowHandle) } `
        -StateOf { param($value) if ($value) { 'closed' } else { 'still open' } } `
        -EachPoll $EachPoll
}

<#
.SYNOPSIS
    Waits until a process has exited and returns its exit code.

.NOTES
    The probe result is wrapped so the last observed state can read "$value.exitCode" for the
    timeout message, and so "still running" ($null) stays unambiguous.

.OUTPUT
    The exit code, or $null for an -Optional timeout.
#>
function Wait-UiaProcessClosed {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] [scriptblock]$ExitCodeProbe,
        [string]$Description,
        [int]$TimeoutSeconds = 0,
        [switch]$Optional
    )

    if (-not $Description) { $Description = 'process to exit' }
    $exited = Wait-UiaCondition -Driver $Driver -Description $Description -TimeoutSeconds $TimeoutSeconds -Optional:$Optional `
        -Probe {
        $code = & $ExitCodeProbe
        if ($null -eq $code) { $null } else { @{ exitCode = [int]$code } }
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'process still running' } else { 'exit code ' + $value.exitCode }
    }
    if ($null -eq $exited) { return $null }
    return [int]$exited.exitCode
}
