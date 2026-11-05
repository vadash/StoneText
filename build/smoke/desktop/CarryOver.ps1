<#
.SYNOPSIS
    The Carry-over screen's rows, the screens' one step label, and the casting screen's preview
    measurement: three reads the UIA tree renders and no C# seam exposes.

.DESCRIPTION
    Every wait below delegates its polling and deadline to the UIA driver, like the casting
    helpers. The screen repaints its rows only on a visit, so a row wait bounds the repaint it
    expects instead of polling for a state the screen will never produce by itself.
#>

# The row identities in tree order, which is the screen's own stake order: the projection sorts
# before it renders, so the order here is what the reader sees.
function Get-CarryOverRowIds {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $keys = @()
    if ($null -eq $live) { return , $keys }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $id = [string]$element.Current.AutomationId
        if ($id -like 'CarryOverRow:*') { $keys += $id.Substring('CarryOverRow:'.Length) }
    }
    return , $keys
}

# One row as the screen renders it. The state word is the element's text; the two actions are
# element presence, because a row offers a button exactly when its projection says it can.
function Get-CarryOverRowState {
    param([IntPtr]$MainHwnd, [string]$RoleKey)
    $row = Find-ElementById $MainHwnd "CarryOverRow:$RoleKey"
    if ($null -eq $row) { return $null }
    $readLabel = {
        param($id)
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $element = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $element) { '' } else { [string]$element.Current.Name }
    }
    # The ambiguity mark is collapsed rather than removed, so its presence alone proves nothing;
    # an offscreen element is the mark a reader cannot see.
    $ambiguousCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CarryOverRowAmbiguous')
    $ambiguousElement = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $ambiguousCondition)
    return [ordered]@{
        roleKey        = $RoleKey
        thisBook       = (& $readLabel 'CarryOverRowThisBook')
        previousBook   = (& $readLabel 'CarryOverRowPreviousBook')
        match          = (& $readLabel 'CarryOverRowMatch')
        ambiguous      = ($null -ne $ambiguousElement -and -not $ambiguousElement.Current.IsOffscreen)
        voice          = (& $readLabel 'CarryOverRowVoice')
        state          = (& $readLabel 'CarryOverRowState')
        dropPresent    = ($null -ne (Find-ElementById $MainHwnd "CarryOverRowDrop:$RoleKey"))
        restorePresent = ($null -ne (Find-ElementById $MainHwnd "CarryOverRowRestore:$RoleKey"))
    }
}

# The row set settles when two consecutive visits read the same identities in the same order; an
# empty read is a screen that has not rendered yet, never a settled screen.
function Wait-CarryOverRows {
    param([IntPtr]$MainHwnd, [int]$Seconds = 30)
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds $Seconds `
        -RequiredReads 2 -Description 'the Carry-over rows to settle into a stable set' `
        -StableKey { param($keys) (@($keys) -join '|') } `
        -Probe {
        $keys = Get-CarryOverRowIds $MainHwnd
        if ($keys.Count -eq 0) { return @() }
        return , $keys
    } -StateOf {
        param($value)
        if (@($value).Count -eq 0) { 'no carry-over rows' } else { 'carry-over rows: ' + (@($value) -join ', ') }
    }
}

function Wait-CarryOverRowState {
    param([IntPtr]$MainHwnd, [string]$RoleKey, [string]$Expected, [int]$Seconds = 20)
    $last = @{ state = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds $Seconds `
        -Description "carry-over row '$RoleKey' state to become '$Expected'" `
        -Probe {
        $state = Get-CarryOverRowState $MainHwnd $RoleKey
        $last.state = if ($null -ne $state) { [string]$state.state } else { '' }
        if ($last.state -eq $Expected) { $state } else { $null }
    } -StateOf {
        param($value)
        "row state '$($last.state)'"
    }
}

# The row's own action button. Both buttons carry their row's identity, so the press addresses one
# row exactly; the wait fails by id when the row does not offer that action.
function Invoke-CarryOverRowAction {
    param([IntPtr]$MainHwnd, [string]$RoleKey, [ValidateSet('Drop', 'Restore')] [string]$Action)
    Invoke-ButtonById $MainHwnd "CarryOverRow${Action}:$RoleKey"
    Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'carry-over row repaint settle'
}

# The one step label the active screen shows. Only the active screen renders, so the single match
# is the current screen's step; a second match would mean two screens painted at once.
function Read-StepLabel {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    if ($null -eq $live) { return '' }
    $textCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $labels = @()
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
        $name = [string]$element.Current.Name
        if ($name -match '^Step \d of 5$') { $labels += $name }
    }
    if ($labels.Count -eq 0) { return '' }
    return [string]$labels[0]
}

# The app writes the last randomize preview's wall time as invariant text, so the reader parses it
# with the same culture and records the number the app measured.
function Read-PreviewDurationMilliseconds {
    param([IntPtr]$MainHwnd)
    $text = Read-ElementName $MainHwnd 'CastingPreviewDuration'
    $milliseconds = 0.0
    if ([double]::TryParse($text, [System.Globalization.NumberStyles]::Float,
            [System.Globalization.CultureInfo]::InvariantCulture, [ref]$milliseconds)) {
        return $milliseconds
    }
    return 0.0
}
