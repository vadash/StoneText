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
