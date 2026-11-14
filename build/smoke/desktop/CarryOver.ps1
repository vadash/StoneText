<#
.SYNOPSIS
    The Carry-over screen's rows, the screens' one step label, and the casting screen's preview
    measurement: three reads the UIA tree renders and no C# seam exposes.

.DESCRIPTION
    Every wait below delegates its polling and deadline to the UIA driver, like the casting
    helpers. The screen repaints its rows only on a visit, so a row wait bounds the repaint it
    expects instead of polling for a state the screen will never produce by itself, and it holds
    out for the full row count because a repaint publishes the new labels over several layout
    passes, never in one atomic swap.
#>

# The row labels in tree order, which is the screen's own stake order: the projection sorts
# before it renders, so the order here is what the reader sees. Each entry carries the element
# the read below works from, so one enumeration answers the whole screen and a repaint between
# two lookups can never answer from a half-rendered tree.
function Get-CarryOverRowElements {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $rows = @()
    if ($null -eq $live) { return , $rows }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $id = [string]$element.Current.AutomationId
        if ($id -like 'CarryOverRow:*') {
            $rows += [pscustomobject]@{ id = $id; roleKey = $id.Substring('CarryOverRow:'.Length); element = $element }
        }
    }
    return , $rows
}

# One row as the screen renders it, read from the row element itself. The state word is the
# element's text; the two actions are element presence, because a row offers a button exactly
# when its projection says it can.
function Read-CarryOverRowElement {
    param($Row)
    if ($null -eq $Row) { return $null }
    $readLabel = {
        param($id)
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $element = $Row.element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $element) { '' } else { [string]$element.Current.Name }
    }
    # The ambiguity mark is collapsed rather than removed, so its presence alone proves nothing;
    # an offscreen element is the mark a reader cannot see.
    $ambiguousCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CarryOverRowAmbiguous')
    $ambiguousElement = $Row.element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $ambiguousCondition)
    $dropButton = Find-RowDescendantButton $Row.element 'CarryOverRowDrop:*'
    $restoreButton = Find-RowDescendantButton $Row.element 'CarryOverRowRestore:*'
    return [ordered]@{
        automationId   = [string]$Row.id
        roleKey        = [string]$Row.roleKey
        thisBook       = (& $readLabel 'CarryOverRowThisBook')
        previousBook   = (& $readLabel 'CarryOverRowPreviousBook')
        match          = (& $readLabel 'CarryOverRowMatch')
        ambiguous      = ($null -ne $ambiguousElement -and -not $ambiguousElement.Current.IsOffscreen)
        voice          = (& $readLabel 'CarryOverRowVoice')
        state          = (& $readLabel 'CarryOverRowState')
        dropPresent    = ($null -ne $dropButton)
        restorePresent = ($null -ne $restoreButton)
        dropButton     = $dropButton
        restoreButton  = $restoreButton
    }
}

# The row's action button, matched by its AutomationId family, because the action buttons carry
# the row identity only through that prefix.
function Find-RowDescendantButton {
    param($RowElement, [string]$Pattern)
    if ($null -eq $RowElement) { return $null }
    $live = Get-UiaLiveElement -Element $RowElement
    if ($null -eq $live) { return $null }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        if (([string]$element.Current.AutomationId) -like $Pattern) { return $element }
    }
    return $null
}

# One row as the screen renders it, addressed by role key. Used after a write, when the screen
# has repainted and the row element the flow held is gone.
function Get-CarryOverRowState {
    param([IntPtr]$MainHwnd, [string]$RoleKey)
    $row = Find-ElementById $MainHwnd "CarryOverRow:$RoleKey"
    if ($null -eq $row) { return $null }
    return (Read-CarryOverRowElement ([pscustomobject]@{
                id = "CarryOverRow:$RoleKey"; roleKey = $RoleKey; element = $row
            }))
}

# The row set settles when two consecutive reads of the tree agree on the identities in order and
# the set holds at least the expected rows; an empty read is a screen that has not rendered yet,
# never a settled screen.
function Wait-CarryOverRows {
    param([IntPtr]$MainHwnd, [int]$ExpectedRows, [int]$Seconds = 30)
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds $Seconds `
        -RequiredReads 2 -Description "the Carry-over rows to settle into their expected set" `
        -StableKey { param($rows) (@($rows | ForEach-Object { $_.id }) -join '|') } `
        -Probe {
        $rows = Get-CarryOverRowElements $MainHwnd
        if ($rows.Count -lt $ExpectedRows) { return @() }
        return , $rows
    } -StateOf {
        param($value)
        $ids = @($value | ForEach-Object { [string]$_.id })
        "carry-over rows: $(@($ids) -join ', ')"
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

# The row's own action button. The element comes from the row read, so the press addresses the
# row the flow reviewed rather than one found again by a string.
function Invoke-CarryOverRowAction {
    param($Row, [ValidateSet('Drop', 'Restore')] [string]$Action)
    $button = if ($Action -eq 'Drop') { $Row.dropButton } else { $Row.restoreButton }
    if ($null -eq $button) { throw "carry-over row '$($Row.roleKey)' offers no $Action button." }
    Invoke-UiaElement -Element $button
    Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'carry-over row repaint settle'
}

# A bounded dump of what the Carry-over screen exposes to automation: every CarryOver* id and
# every element whose text names a carried character. The row reads fail by absence, and this is
# the observation that tells a missing row apart from a missing label.
function Get-CarryOverScreenTree {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $lines = @()
    if ($null -eq $live) { return , $lines }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $id = [string]$element.Current.AutomationId
        $name = [string]$element.Current.Name
        if ($id -like 'CarryOver*' -or $name -match '^(Bob|Carol|Dave|Eve|Frank)\b') {
            $kind = [string]$element.Current.ControlType.ProgrammaticName -replace '^ControlType\.', ''
            $lines += "$kind|$id|$name"
        }
        if ($lines.Count -ge 60) { break }
    }
    return , $lines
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
        if ($name -match '^(Step \d of 4|Optional)$') { $labels += $name }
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
