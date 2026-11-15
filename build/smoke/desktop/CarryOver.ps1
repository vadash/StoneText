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

# The one step label the active screen shows, read only inside that screen's own page.
# The marker that exists names the active page, so zero or two visible markers means no
# single active screen and fails the step: Help, Settings, and Voice carry no marker and
# never render a step label, and a second marker would mean two screens painted at once.
# A second label inside the page fails the step for the same reason; a blank return would
# record a passing step with no label, so the step fails instead.
function Read-StepLabel {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    if ($null -eq $live) { throw 'the application window is not reachable, so the step label cannot be read.' }
    $idProperty = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
    $markers = @('ImportButton', 'RenameReviewButton', 'CarryOverHeader', 'CastingHeader', 'StartConvertingButton')
    $pages = @()
    foreach ($marker in $markers) {
        $markerCondition = New-Object System.Windows.Automation.PropertyCondition($idProperty, $marker)
        $markerElement = $live.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $markerCondition)
        if ($null -ne $markerElement -and -not $markerElement.Current.IsOffscreen) { $pages += $markerElement }
    }
    if ($pages.Count -ne 1) {
        $foundIds = @($pages | ForEach-Object { [string]$_.Current.AutomationId })
        throw ("expected exactly one visible screen marker, found {0}: {1}." -f $pages.Count, ($foundIds -join ', '))
    }
    # The page holds its marker while the rail and dock do not, so the highest ancestor
    # below the rail-bearing split is the page itself. Plain layout panels expose no peer,
    # so the climb lands on the page's own scroller wherever the page has one; the casting
    # page is a bare grid, and the climb then ends at the window with the collapsed pages
    # still absent. The rail names its own unnumbered entry Optional, so a window-wide scope
    # still reaches it: a label owned by a rail button is never the screen's step, and the
    # raw view keeps the button on the label's ancestor path.
    $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
    $railCondition = New-Object System.Windows.Automation.PropertyCondition($idProperty, 'RailBook')
    $railIds = @('RailBook', 'RailReview', 'RailCarryOver', 'RailCasting', 'RailConversion')
    $scope = $null
    $node = $pages[0]
    while ($true) {
        $parent = $walker.GetParent($node)
        if ($null -eq $parent) { break }
        if ([IntPtr]$parent.Current.NativeWindowHandle -eq $MainHwnd) { break }
        if ($null -ne $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $railCondition)) { break }
        $scope = $parent
        $node = $parent
    }
    if ($null -eq $scope) { $scope = $live }
    $textCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $labels = @()
    foreach ($element in $scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
        $name = [string]$element.Current.Name
        if ($name -notmatch '^(Step \d of 4|Optional)$') { continue }
        $ownedByRail = $false
        $cursor = $element
        while ($true) {
            $cursor = $walker.GetParent($cursor)
            if ($null -eq $cursor) { break }
            if ($railIds -contains [string]$cursor.Current.AutomationId) { $ownedByRail = $true; break }
            if ([IntPtr]$cursor.Current.NativeWindowHandle -eq $MainHwnd) { break }
        }
        if (-not $ownedByRail) { $labels += $name }
    }
    if ($labels.Count -ne 1) {
        throw ("expected exactly one step label inside the active screen, found {0}: {1}." -f $labels.Count, ($labels -join ', '))
    }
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
