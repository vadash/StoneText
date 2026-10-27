<#
.SYNOPSIS
    Casting row, role, filter, readiness, and preference helpers, grouped in one part because
    their waits call each other and every one re-walks the live UIA tree.
#>

# Casting-phase UIA helpers, shared by the CastingManual, CastingAutomatic, and EdgePreview
# cases. Every wait below delegates its polling and deadlines to the UIA driver.
function Invoke-ButtonById {
    param([IntPtr]$MainHwnd, [string]$Id, [int]$Seconds = 30)
    $button = Wait-ElementById $MainHwnd $Id -Seconds $Seconds
    Invoke-UiaElement -Element $button
}

function Get-CastingRowIds {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $ids = @()
    if ($null -eq $live) { return , $ids }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $id = [string]$element.Current.AutomationId
        if ($id -like 'CastingRow:*') { $ids += $id.Substring('CastingRow:'.Length) }
    }
    return , $ids
}

# Settles when the sorted row set is identical across two reads and satisfies the
# membership predicate; every read re-walks because filter toggles rebuild rows.
function Wait-CastingRows {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -RequiredReads 2 `
        -Description 'the casting rows to settle into the expected state' `
        -StableKey { param($ids) (@($ids | Sort-Object) -join '|') } `
        -Probe {
        $ids = Get-CastingRowIds $MainHwnd
        if ($ids.Count -eq 0 -or -not (& $Predicate $ids)) { return @() }
        return , $ids
    } -StateOf {
        param($value)
        if ($null -eq $value -or @($value).Count -eq 0) { 'no casting rows' } else { 'casting rows: ' + (@($value | Sort-Object) -join ', ') }
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
    }
}

function Get-RoleRowIds {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $ids = @()
    if ($null -eq $live) { return , $ids }
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $id = [string]$element.Current.AutomationId
        if ($id -like 'CastingRoleRow:*') { $ids += $id }
    }
    return , $ids
}

function Get-RoleRowState {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
    $row = Find-ElementById $MainHwnd $RoleAutoId
    if ($null -eq $row) { return $null }
    $assignCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleAssignment')
    $assign = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $assignCondition)
    $problemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProblem')
    $problem = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $problemCondition)
    $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
    $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
    $preference = ''
    if ($null -ne $combo) {
        try {
            $selection = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selection.Count -ge 1) { $preference = [string]$selection[0].Current.Name }
        } catch { $preference = '' }
    }
    return [ordered]@{
        assignment = $(if ($null -ne $assign) { [string]$assign.Current.Name } else { '' })
        problem    = $(if ($null -ne $problem) { [string]$problem.Current.Name } else { '' })
        preference = $preference
    }
}

function Wait-RoleAssignment {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Expected)
    $last = @{ assignment = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 15 `
        -Description "role '$RoleAutoId' assignment to become '$Expected'" `
        -Probe {
        $state = Get-RoleRowState $MainHwnd $RoleAutoId
        $last.assignment = if ($null -ne $state) { [string]$state.assignment } else { '' }
        if ($last.assignment -eq $Expected) { $last.assignment } else { $null }
    } -StateOf {
        param($value)
        "assignment '$($last.assignment)'"
    }
}

# Role rows are containers of a single-select ListBox with no checkbox: climb
# from the labeled row to the first ancestor carrying SelectionItemPattern.
function Select-RoleRow {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
    $row = Wait-ElementById $MainHwnd $RoleAutoId
    Select-UiaItem -Element $row -ClimbParent
}

function Wait-PickerTitle {
    param([IntPtr]$MainHwnd, [string]$RoleDisplayName)
    if (-not $RoleDisplayName) { throw 'picker title wait needs a nonempty role display name.' }
    $last = @{ name = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 10 `
        -Description "the picker title naming role '$RoleDisplayName'" `
        -Probe {
        $title = Find-ElementById $MainHwnd 'CastingPickerTitle'
        $last.name = if ($null -ne $title) { [string]$title.Current.Name } else { '' }
        if ($last.name.Contains($RoleDisplayName)) { $last.name } else { $null }
    } -StateOf {
        param($value)
        "title '$($last.name)'"
    }
}

function Get-CastingRowState {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Find-ElementById $MainHwnd "CastingRow:$VoiceId"
    if ($null -eq $row) { return $null }
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    return [ordered]@{
        present         = $true
        rowName         = [string]$row.Current.Name
        checkboxPresent = ($null -ne $checkbox)
        checkboxEnabled = ($null -ne $checkbox -and $checkbox.Current.IsEnabled)
        checked         = ($null -ne $checkbox -and (Get-UiaToggleState -Element $checkbox) -eq 'On')
    }
}

function Invoke-CastingRowSelect {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    if ($null -eq $checkbox) { throw "select control not found in casting row $VoiceId" }
    if (-not $checkbox.Current.IsEnabled) { throw "select control is disabled for casting row $VoiceId" }
    [void](Set-UiaToggle -Element $checkbox -Want $true)
}

# The reserved-voice refusal has two surfaces: the disabled select control, and
# the view model's restore when a container-level selection still slips
# through. Both attempts and the post-state are recorded.
function Invoke-ReservedRowSelect {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    $result = [ordered]@{
        voiceId                  = $VoiceId
        checkboxPresent          = ($null -ne $checkbox)
        checkboxDisabled         = ($null -ne $checkbox -and -not $checkbox.Current.IsEnabled)
        toggleThrew              = $false
        toggleError              = ''
        containerSelectAttempted = $false
    }
    if ($null -eq $checkbox) { return $result }
    try {
        [void](Set-UiaToggle -Element $checkbox -Want $true)
        Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'reserved-voice toggle settle'
    } catch {
        $result.toggleThrew = $true
        $result.toggleError = $_.Exception.GetType().Name + ': ' + [string]$_.Exception.Message
    }
    try {
        Select-UiaItem -Element $row -ClimbParent
        $result.containerSelectAttempted = $true
    } catch {
        # The refusal is the observed result: the attempt records only that it threw.
        Write-Verbose "row select refused: $($_.Exception.Message)"
    }
    Wait-UiaSettle -Driver $driver -Milliseconds 600 -Reason 'reserved-voice restore settle'
    return $result
}

function Set-FilterToggle {
    param([IntPtr]$MainHwnd, [string]$AutomationId, [bool]$Want)
    $checkbox = Wait-ElementById $MainHwnd $AutomationId
    $before = Get-UiaToggleState -Element $checkbox
    [void](Set-UiaToggle -Element $checkbox -Want $Want)
    if ($before -ne (Get-UiaToggleState -Element $checkbox)) {
        Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'accent filter rebuild settle'
    }
}

function Read-ReadinessText {
    param([IntPtr]$MainHwnd)
    $element = Find-ElementById $MainHwnd 'CastingReadiness'
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}

function Read-StaleNotice {
    param([IntPtr]$MainHwnd)
    $element = Find-ElementById $MainHwnd 'CastingStaleNotice'
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}

function Wait-ReadinessText {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
    $last = @{ text = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
        -Description 'the casting readiness text to reach the expected state' `
        -Probe {
        $last.text = Read-ReadinessText $MainHwnd
        if (& $Predicate $last.text) { $last.text } else { $null }
    } -StateOf {
        param($value)
        "readiness '$($last.text)'"
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected failure dialog while waiting on readiness: ' + ($failureLines -join ' | ')) }
    }
}

# The character's preference editor: expand the row's combo, pick by name,
# collapse. The popup realizes its items only while expanded.
function Set-RolePreference {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Choice)
    $row = Wait-ElementById $MainHwnd $RoleAutoId
    $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
    $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
    if ($null -eq $combo) { throw "preference combo not found in $RoleAutoId" }
    Set-UiaExpanded -Element $combo
    Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'preference popup realization settle'
    try {
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $Choice)
        $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
        if ($null -eq $item) { throw "preference choice '$Choice' not offered in $RoleAutoId" }
        Select-UiaItem -Element $item
    } finally {
        Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'preference collapse settle'
        try { Set-UiaExpanded -Element $combo -Collapse } catch {
            Write-Verbose "collapse cleanup only: $($_.Exception.Message)"
        }
    }
}
