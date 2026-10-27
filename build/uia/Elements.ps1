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
