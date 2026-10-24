<#
.SYNOPSIS
    One implementation of the UI Automation primitives the desktop smoke scenarios drive.

.DESCRIPTION
    This module owns UIA waits, deadline arithmetic, pattern invocation, window and process
    close waits, and element screenshots. Scenario bodies call these functions instead of
    computing deadlines, sleeping, or polling elements themselves; a timeout always reports
    the element searched for, the elapsed time, and the last observed state.

    The module loads without UIAutomationClient because its self-test must run on a machine
    with no interactive desktop. UIA types are referenced only inside function bodies that a
    live worker calls: PowerShell resolves them at call time, never at dot-source time. For
    the same reason no parameter is typed with a UIA type, since a param() block is resolved
    when the function is called and would fail inside the desktop-free checks run.
#>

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
    Returns the driver's run deadline.
#>
function Get-UiaDriverDeadline {
    param($Driver)
    return [datetime]$Driver.DeadlineUtc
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

<#
.SYNOPSIS
    Returns a fresh element bound to the live UIA tree.

.NOTES
    Every poll re-fetches so the caller never reads a stale reference. A window handle
    re-fetches the window; an element without its own handle is returned as-is.
#>
function Get-UiaLiveElement {
    param($Element)
    if ($null -eq $Element) { return $null }
    if ($Element -is [IntPtr]) {
        if ($Element -eq [IntPtr]::Zero) { return $null }
        return [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Element)
    }
    $handle = [IntPtr]$Element.Current.NativeWindowHandle
    if ($handle -eq [IntPtr]::Zero) { return $Element }
    return [System.Windows.Automation.AutomationElement]::FromHandle($handle)
}

<#
.SYNOPSIS
    Finds one element by selector, or returns $null.

.PARAMETER Scope
    Descendants (default), Children, or Subtree, relative to the window or driver root.

.PARAMETER Where
    Client-side predicate over a scoped walk; the first accepted element wins. Selectors, when
    also given, narrow the walk before the predicate runs.
#>
function Find-UiaElement {
    param(
        $Driver,
        $Window,
        [string]$AutomationId,
        [string]$Name,
        $ControlType,
        $Condition,
        [scriptblock]$Where,
        [ValidateSet('Descendants', 'Children', 'Subtree')]
        [string]$Scope = 'Descendants'
    )

    $target = if ($null -ne $Window) { Get-UiaLiveElement -Element $Window }
    elseif ($Driver -and $Driver.Root) { $Driver.Root }
    else { $null }
    if ($null -eq $target) { return $null }

    $conditions = New-Object System.Collections.ArrayList
    if ($Condition) { [void]$conditions.Add($Condition) }
    if ($AutomationId) {
        [void]$conditions.Add((New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)))
    }
    if ($Name) {
        [void]$conditions.Add((New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::NameProperty, $Name)))
    }
    if ($ControlType) {
        [void]$conditions.Add((New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ControlType)))
    }

    $treeScope = [System.Windows.Automation.TreeScope]$Scope
    if ($conditions.Count -gt 0) {
        $conditionObject = if ($conditions.Count -eq 1) {
            $conditions[0]
        } else {
            New-Object System.Windows.Automation.AndCondition -ArgumentList @($conditions)
        }
    } else {
        $conditionObject = [System.Windows.Automation.Condition]::TrueCondition
    }

    if ($Where) {
        foreach ($element in $target.FindAll($treeScope, $conditionObject)) {
            if (& $Where $element) { return $element }
        }
        return $null
    }
    if ($conditions.Count -eq 0) { return $null }
    return $target.FindFirst($treeScope, $conditionObject)
}

<#
.SYNOPSIS
    Waits for one element by selector and returns it; a timeout reports what was awaited.
#>
function Wait-UiaElement {
    param(
        [Parameter(Mandatory)] $Driver,
        $Window,
        [string]$AutomationId,
        [string]$Name,
        $ControlType,
        $Condition,
        [scriptblock]$Where,
        [ValidateSet('Descendants', 'Children', 'Subtree')]
        [string]$Scope = 'Descendants',
        [Parameter(Mandatory)] [string]$Description,
        [int]$TimeoutSeconds = 0
    )

    $found = $null
    return Wait-UiaCondition -Driver $Driver -Description $Description -TimeoutSeconds $TimeoutSeconds `
        -Probe {
        $found = Find-UiaElement -Driver $Driver -Window $Window -AutomationId $AutomationId `
            -Name $Name -ControlType $ControlType -Condition $Condition -Where $Where -Scope $Scope
        if ($null -ne $found) { $found } else { $null }
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'element not found' } else { Get-UiaElementState -Element $value }
    }
}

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

<#
.SYNOPSIS
    Renders the observable state of one element, or the staleness error.
#>
function Get-UiaElementState {
    param($Element)
    try {
        $current = $Element.Current
        return ('AutomationId={0}, Name={1}, ControlType={2}, enabled={3}, offscreen={4}' -f
            $current.AutomationId,
            $current.Name,
            $current.ControlType.ProgrammaticName,
            $current.IsEnabled,
            $current.IsOffscreen)
    } catch {
        return ('stale element: ' + [string]$_.Exception.Message)
    }
}

<#
.SYNOPSIS
    Invokes the element through InvokePattern; disabled elements are a named failure.
#>
function Invoke-UiaElement {
    param($Element, [switch]$AllowDisabled)
    $live = Get-UiaLiveElement -Element $Element
    if ($null -eq $live) { throw 'UIA cannot invoke a null element.' }
    if (-not $AllowDisabled -and -not $live.Current.IsEnabled) {
        throw ('element is disabled: ' + (Get-UiaElementState -Element $live))
    }
    ($live.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
}

<#
.SYNOPSIS
    Returns the element's toggle state as 'On' or 'Off'.
#>
function Get-UiaToggleState {
    param($Element)
    $live = Get-UiaLiveElement -Element $Element
    return [string]($live.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)
}

<#
.SYNOPSIS
    Sets a toggle to the wanted state only when it differs, then returns the final state.
#>
function Set-UiaToggle {
    param($Element, [bool]$Want = $true)
    $live = Get-UiaLiveElement -Element $Element
    $pattern = $live.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $wantText = if ($Want) { 'On' } else { 'Off' }
    if ([string]$pattern.Current.ToggleState -ne $wantText) { $pattern.Toggle() }
    return [string]$pattern.Current.ToggleState
}

<#
.SYNOPSIS
    Writes a value through ValuePattern.
#>
function Set-UiaValue {
    param($Element, [Parameter(Mandatory)] [string]$Value)
    $live = Get-UiaLiveElement -Element $Element
    ($live.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue($Value)
}

<#
.SYNOPSIS
    Selects a list item; -ClimbParent walks up to ten ancestors for a selectable container.

.NOTES
    Role rows are labeled containers: the selectable target is the nearest ancestor that
    offers SelectionItemPattern, so the walk starts at the element itself.
#>
function Select-UiaItem {
    param($Element, [switch]$ClimbParent)
    $live = Get-UiaLiveElement -Element $Element
    if ($null -eq $live) { throw 'UIA cannot select a null element.' }
    if (-not $ClimbParent) {
        ($live.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        return
    }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $node = $live
    for ($depth = 0; $depth -lt 10 -and $null -ne $node; $depth++) {
        try {
            ($node.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
            return
        } catch {
            $node = $walker.GetParent($node)
        }
    }
    throw ('no selectable container found for ' + (Get-UiaElementState -Element $live))
}

<#
.SYNOPSIS
    Expands the element, or collapses it with -Collapse.
#>
function Set-UiaExpanded {
    param($Element, [switch]$Collapse)
    $live = Get-UiaLiveElement -Element $Element
    $pattern = $live.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($Collapse) { $pattern.Collapse() } else { $pattern.Expand() }
}

<#
.SYNOPSIS
    Closes the window through WindowPattern.
#>
function Close-UiaWindow {
    param($Element)
    $live = Get-UiaLiveElement -Element $Element
    ($live.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)).Close()
}

<#
.SYNOPSIS
    Saves a PNG screenshot of one element's native window under the evidence directory.

.PARAMETER Name
    Base file name; the file lands at <EvidenceDirectory>/<Name>.png.
#>
function Save-UiaScreenshot {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] $Element,
        [Parameter(Mandatory)] [string]$Name
    )

    if (-not $Driver.EvidenceDirectory) { throw 'UIA screenshot needs an evidence directory.' }
    if (-not (Test-Path -LiteralPath $Driver.EvidenceDirectory)) {
        throw ("UIA screenshot evidence directory does not exist: " + $Driver.EvidenceDirectory)
    }
    $hwnd = [IntPtr]$Element.Current.NativeWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) { return }
    $rect = New-Object StoneTextSmoke.Launcher+RECT
    [void][StoneTextSmoke.Launcher]::GetWindowRect($hwnd, [ref]$rect)
    $width = [Math]::Max(1, $rect.Right - $rect.Left)
    $height = [Math]::Max(1, $rect.Bottom - $rect.Top)
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    [void][StoneTextSmoke.Launcher]::PrintWindow($hwnd, $hdc, [uint32]2)  # PW_RENDERFULLCONTENT
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    try {
        $bitmap.Save((Join-Path $Driver.EvidenceDirectory "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $bitmap.Dispose()
    }
}

# Throws with the module's failure prefix; shared by every self-test claim.
function Assert-UiaSelfTest {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw ('UIA driver self-test: ' + $Message) }
}

<#
.SYNOPSIS
    Proves the driver contract without a desktop, UIA assemblies, or an application launch.

.NOTES
    Everything here is deadline arithmetic, formatting, and probe polling, so the checks run
    stays fast on a machine with no interactive desktop.
#>
function Invoke-UiaDriverSelfTest {

    $started = [DateTime]::UtcNow
    $driver = New-UiaDriver -TimeoutSeconds 5
    Assert-UiaSelfTest (($driver.DeadlineUtc -ge $started.AddSeconds(4)) -and ($driver.DeadlineUtc -le $started.AddSeconds(6))) `
        "driver deadline for 5s is not between now+4s and now+6s (got $($driver.DeadlineUtc.ToString('o')))."
    Assert-UiaSelfTest ((Get-UiaDriverDeadline -Driver $driver) -eq $driver.DeadlineUtc) `
        'Get-UiaDriverDeadline did not return the driver deadline.'
    Assert-UiaSelfTest ((Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds 0) -eq $driver.DeadlineUtc) `
        'a zero wait timeout did not resolve to the driver deadline.'
    $explicit = Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds 7
    $explicitGap = ($explicit - [DateTime]::UtcNow).TotalSeconds
    Assert-UiaSelfTest (($explicitGap -gt 6.0) -and ($explicitGap -lt 8.0)) `
        "an explicit 7s wait did not resolve to about now+7s (got $explicitGap)."
    $negativeThrew = $false
    try { Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds -1 | Out-Null } catch { $negativeThrew = $true }
    Assert-UiaSelfTest $negativeThrew 'a negative wait timeout did not throw.'

    $timeoutMessage = Format-UiaTimeout -Description 'the frobnicator to appear' -Elapsed 12.3 -LastState 'still missing'
    Assert-UiaSelfTest ($timeoutMessage.Contains('the frobnicator to appear')) 'timeout text lacks the description.'
    Assert-UiaSelfTest ($timeoutMessage.Contains('12.3s')) 'timeout text lacks the elapsed seconds.'
    Assert-UiaSelfTest ($timeoutMessage.Contains('still missing')) 'timeout text lacks the last state.'

    Assert-UiaSelfTest ((Format-UiaObserved -Value $null) -eq 'nothing observed') 'null did not render as nothing observed.'
    Assert-UiaSelfTest ((Format-UiaObserved -Value $true) -eq 'True') 'true did not render as True.'
    Assert-UiaSelfTest ((Format-UiaObserved -Value $false) -eq 'False') 'false did not render as False.'
    Assert-UiaSelfTest ((Format-UiaObserved -Value @()) -eq 'empty set') 'an empty array did not render as empty set.'
    Assert-UiaSelfTest ((Format-UiaObserved -Value @('one', 'two')) -eq 'one, two') 'an array did not join with commas.'
    Assert-UiaSelfTest ((Format-UiaObserved -Value 0) -eq '0') 'zero did not render as zero.'

    # Positive path: two failed reads, then the value; the wait must return it.
    $reads = @{ count = 0 }
    $positive = Wait-UiaCondition -Driver $driver -Description 'the late value' -PollMilliseconds 25 -TimeoutSeconds 2 `
        -Probe {
        $reads.count++
        if ($reads.count -lt 3) { $null } else { 'ready' }
    }
    Assert-UiaSelfTest ($positive -eq 'ready') "the positive wait returned '$positive' instead of 'ready'."
    Assert-UiaSelfTest ($reads.count -eq 3) "the positive wait read $($reads.count) times, expected three."

    # RequiredReads 2 needs two consecutive agreeing reads; the stable key decides agreement.
    $settleReads = @{ count = 0 }
    $settled = Wait-UiaCondition -Driver $driver -Description 'two agreeing reads' -PollMilliseconds 25 -TimeoutSeconds 2 `
        -RequiredReads 2 -StableKey { param($value) 'constant' } `
        -Probe {
        $settleReads.count++
        @(@($settleReads.count), 'x')
    }
    Assert-UiaSelfTest ($settled.Count -eq 2) 'the two-read wait did not return the settled value.'
    Assert-UiaSelfTest ($settleReads.count -eq 2) "the two-read wait read $($settleReads.count) times, expected two."

    # A single satisfying read must not satisfy RequiredReads 2; the timeout reports all three facts.
    $singleReads = @{ count = 0 }
    $rejectMessage = ''
    try {
        Wait-UiaCondition -Driver $driver -Description 'the never-settling state' -PollMilliseconds 50 -TimeoutSeconds 1 `
            -RequiredReads 2 -StateOf { param($value) 'single read only' } `
            -Probe {
            $singleReads.count++
            if ($singleReads.count -eq 1) { 'once' } else { $null }
        } | Out-Null
    } catch {
        $rejectMessage = [string]$_.Exception.Message
    }
    Assert-UiaSelfTest ($rejectMessage.Length -gt 0) 'the never-settling wait did not time out.'
    Assert-UiaSelfTest ($rejectMessage.Contains('the never-settling state')) 'the timeout lacks the awaited description.'
    Assert-UiaSelfTest ($rejectMessage -match '\d+\.\d+s') 'the timeout lacks an elapsed seconds figure.'
    Assert-UiaSelfTest ($rejectMessage.Contains('single read only')) 'the timeout lacks the last observed state.'
    Assert-UiaSelfTest ($singleReads.count -ge 3) 'the never-settling wait accepted a single satisfying read early.'

    # $false, $null, and an empty array never satisfy; -Optional returns $null instead of throwing.
    $cycling = @{ values = @($false, $null, @()); index = 0 }
    $optional = Wait-UiaCondition -Driver $driver -Description 'values that never satisfy' -PollMilliseconds 25 `
        -TimeoutSeconds 1 -Optional `
        -Probe {
        $value = $cycling.values[$cycling.index % 3]
        $cycling.index++
        $value
    }
    Assert-UiaSelfTest ($null -eq $optional) 'an optional timeout did not return null.'
    Assert-UiaSelfTest ($cycling.index -ge 3) 'the non-satisfying probe did not run every value.'

    # Zero and the empty string are real observations and satisfy immediately.
    $zero = Wait-UiaCondition -Driver $driver -Description 'exit code zero' -TimeoutSeconds 1 -Probe { 0 }
    Assert-UiaSelfTest ($zero -eq 0) "exit code 0 did not satisfy the wait (got '$zero')."
    $emptyString = Wait-UiaCondition -Driver $driver -Description 'an empty text' -TimeoutSeconds 1 -Probe { '' }
    Assert-UiaSelfTest ($emptyString -eq '') 'an empty string did not satisfy the wait.'

    Write-Host 'UIA driver self-test passed: deadline arithmetic, timeout formatting with description/elapsed/last state, observed-value rendering, positive polling, RequiredReads with a stable key, rejection of a single satisfying read, optional timeouts, and the exit-code-zero satisfaction rule.'
}
