<#
.SYNOPSIS
    Casting row, role, filter, readiness, preference, and catalog helpers, grouped in one part
    because their waits call each other and every one re-walks the live UIA tree.
#>

# Casting-phase UIA helpers, shared by the casting and conversion smoke flows. Every wait below
# delegates its polling and deadlines to the UIA driver.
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

# The offline provider's voice ids come from the staged Phonon catalogue the app itself
# reads: the first English row of the wanted gender and, when the caller names one, the wanted
# locale, in catalogue order, whose tensor is on disk. Reading the asset is what keeps a
# scenario from naming a voice id of its own, and the assignment the app then reports proves the
# row's gender rule held.
function Get-PhononFallbackVoiceId {
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [ValidateSet('female', 'male')] [string]$Gender,
        # The staging locale to match; unnamed, every English locale qualifies except the
        # character rows the app never offers a role.
        [string]$Locale = '',
        # Voice ids the caller has already spent on another row.
        [string[]]$Exclude = @()
    )
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    $components = @($pin.components)
    if ($components.Count -eq 0) { throw "the Phonon pin records no component: $ManifestPath" }
    $component = $components[0]
    foreach ($candidate in $components) {
        if (Test-Path -LiteralPath (Join-Path $AppDir ([string]$candidate.staged_path)) -PathType Container) {
            $component = $candidate
            break
        }
    }
    $runtimeDir = Join-Path $AppDir ([string]$component.staged_path)
    $catalogPath = Join-Path $runtimeDir ([string]$component.catalog.name)
    if (-not (Test-Path -LiteralPath $catalogPath)) { throw "the staged Phonon catalogue is missing: $catalogPath" }
    foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $row = $line | ConvertFrom-Json
        if ([string]$row.language -ne 'en') { continue }
        if ([string]$row.gender -ne $Gender) { continue }
        if ($Locale) {
            if ([string]$row.locale -ne $Locale) { continue }
        } elseif ([string]$row.locale -eq 'characters') { continue }
        # The app's own reader drops a row with no id or no asset file, so it never offers one.
        $voiceId = [string]$row.voice_id
        if ([string]::IsNullOrEmpty($voiceId) -or [string]::IsNullOrEmpty([string]$row.filename)) { continue }
        if (@($Exclude) -contains $voiceId) { continue }
        $tensor = Join-Path $runtimeDir ([string]$row.filename)
        if (-not (Test-Path -LiteralPath $tensor -PathType Leaf)) { continue }
        return $voiceId
    }
    $forLocale = if ($Locale) { " for locale '$Locale'" } else { '' }
    throw "the staged Phonon catalogue holds no usable English $Gender voice$forLocale."
}

# The OmniVoice designed voices come from the pinned catalog the staged app itself reads: the
# first English row of the wanted gender and, when the caller names one, the wanted locale, in
# catalog order. The row's design string is the provider fact synthesis sends; the scenario only
# names the id, so the app's own catalog reader stays the source of what the row says.
function Get-DesignedVoiceId {
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [Parameter(Mandatory)] [ValidateSet('female', 'male')] [string]$Gender,
        [string]$Locale = '',
        [string[]]$Exclude = @()
    )
    $catalogPath = Join-Path $AppDir 'workers/omnivoice/catalog.jsonl'
    if (-not (Test-Path -LiteralPath $catalogPath)) { throw "the staged OmniVoice catalog is missing: $catalogPath" }
    foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $row = $line | ConvertFrom-Json
        if ([string]$row.language -ne 'en') { continue }
        if ([string]$row.gender -ne $Gender) { continue }
        if ($Locale -and [string]$row.locale -ne $Locale) { continue }
        $voiceId = [string]$row.voice_id
        if ([string]::IsNullOrEmpty($voiceId)) { continue }
        if (@($Exclude) -contains $voiceId) { continue }
        return $voiceId
    }
    $forLocale = if ($Locale) { " for locale '$Locale'" } else { '' }
    throw "the staged OmniVoice catalog holds no usable English $Gender voice$forLocale."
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

# The one spoken name a role row carries, its assignment line, and the readiness problem the row
# reports through HelpText. A role row has no problem text block of its own in the v4 shell: the
# problem is the label's help text, and the spoken name is the label's automation name.
function Get-RoleRowState {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId)
    $row = Find-ElementById $MainHwnd $RoleAutoId
    if ($null -eq $row) { return $null }
    $assignCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleAssignment')
    $assign = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $assignCondition)
    $provCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProvenance')
    $prov = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $provCondition)
    $chipCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreferenceChip')
    $chip = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $chipCondition)
    $preference = ''
    $selected = $false
    try {
        $selected = [bool]($row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected)
    } catch {
        $selected = $false
    }
    if ($selected) {
        # The preference editor lives on the selected-role strip, never on the row.
        $combo = Find-ElementById $MainHwnd 'CastingSelectedRolePreference'
        if ($null -ne $combo) {
            try {
                $selection = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                if ($selection.Count -ge 1) { $preference = [string]$selection[0].Current.Name }
            } catch {
                $preference = ''
            }
        }
    }
    return [ordered]@{
        assignment     = $(if ($null -ne $assign) { [string]$assign.Current.Name } else { '' })
        provenance     = $(if ($null -ne $prov) { [string]$prov.Current.Name } else { '' })
        preferenceChip = $(if ($null -ne $chip) { [string]$chip.Current.Name } else { '' })
        problem        = [string]$row.Current.HelpText
        accessibleName = [string]$row.Current.Name
        selected       = $selected
        preference     = $preference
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

# Matches a role's rendered assignment against a wildcard, for a voice whose display name is
# known from the picker row but whose gender the flow does not name.
function Wait-RoleAssignmentLike {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Pattern)
    $last = @{ assignment = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 15 `
        -Description "role '$RoleAutoId' assignment to match '$Pattern'" `
        -Probe {
        $state = Get-RoleRowState $MainHwnd $RoleAutoId
        $last.assignment = if ($null -ne $state) { [string]$state.assignment } else { '' }
        if ($last.assignment -like $Pattern) { $last.assignment } else { $null }
    } -StateOf {
        param($value)
        "assignment '$($last.assignment)'"
    }
}

# One role takes one voice by hand: select the row, prove the picker retargeted through the
# shared display name, press the voice's select control, and prove the assignment landed.
function Set-SmokeRoleVoice {
    param([IntPtr]$MainHwnd, [string]$RoleId, [string]$RoleTitle, [string]$VoiceId, [string]$ExpectedLabel)
    Select-RoleRow $MainHwnd $RoleId
    [void](Wait-PickerTitle $MainHwnd $RoleTitle)
    Invoke-CastingRowSelect $MainHwnd $VoiceId
    return [string](Wait-RoleAssignment $MainHwnd $RoleId $ExpectedLabel)
}

# The picker row's display name is the first part of its spoken name; a flow that picked a voice
# from the live catalog uses it to build the role line without re-reading the service.
function Get-PickerDisplayName {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $state = Get-CastingRowState $MainHwnd $VoiceId
    if ($null -eq $state) { return '' }
    return ([string]$state.accessibleName -split ',')[0].Trim()
}

# The role line names the provider product, the catalog display name, and the metadata gender
# tag. These helpers read the same staged catalogs the app reads, so a flow names no display
# text of its own.
function Get-PhononVoiceRow {
    param([string]$AppDir, [string]$ManifestPath, [string]$VoiceId)
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    $components = @($pin.components)
    if ($components.Count -eq 0) { throw "the Phonon pin records no component: $ManifestPath" }
    foreach ($candidate in $components) {
        $runtimeDir = Join-Path $AppDir ([string]$candidate.staged_path)
        $catalogPath = Join-Path $runtimeDir ([string]$candidate.catalog.name)
        if (-not (Test-Path -LiteralPath $catalogPath)) { continue }
        foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $row = $line | ConvertFrom-Json
            if ([string]$row.voice_id -eq $VoiceId) { return $row }
        }
    }
    throw "the staged Phonon catalogue holds no row for voice '$VoiceId'."
}

function Get-PhononAssignmentLabel {
    param([string]$AppDir, [string]$ManifestPath, [string]$VoiceId)
    $row = Get-PhononVoiceRow -AppDir $AppDir -ManifestPath $ManifestPath -VoiceId $VoiceId
    $tag = if ([string]$row.gender -eq 'female') { 'F' } elseif ([string]$row.gender -eq 'male') { 'M' } else { '?' }
    return "[$tag] Phonon-$([string]$row.name)"
}

function Get-DesignedVoiceRow {
    param([string]$AppDir, [string]$VoiceId)
    $catalogPath = Join-Path $AppDir 'workers/omnivoice/catalog.jsonl'
    if (-not (Test-Path -LiteralPath $catalogPath)) { throw "the staged OmniVoice catalog is missing: $catalogPath" }
    foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $row = $line | ConvertFrom-Json
        if ([string]$row.voice_id -eq $VoiceId) { return $row }
    }
    throw "the staged OmniVoice catalog holds no row for voice '$VoiceId'."
}

function Get-DesignedAssignmentLabel {
    param([string]$AppDir, [string]$VoiceId)
    $row = Get-DesignedVoiceRow -AppDir $AppDir -VoiceId $VoiceId
    $tag = if ([string]$row.gender -eq 'female') { 'F' } elseif ([string]$row.gender -eq 'male') { 'M' } else { '?' }
    return "[$tag] OmniVoice-$([string]$row.name)"
}

function Get-EdgeAssignmentLabel {
    param([string]$VoiceId, [ValidateSet('F', 'M', '?')] [string]$Gender)
    $persona = $VoiceId.Substring($VoiceId.LastIndexOf('-') + 1)
    $persona = $persona -replace 'MultilingualNeural$', '' -replace 'Neural$', ''
    return "[$Gender] Edge-$persona"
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

# One picker row as the shell renders it: the row's spoken name carries its accent, its holder,
# and the current-choice mark; the select control is the name button, and the play control is the
# small button beside it.
function Get-CastingRowState {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Find-ElementById $MainHwnd "CastingRow:$VoiceId"
    if ($null -eq $row) { return $null }
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $select = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    $playCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowPlay')
    $play = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $playCondition)
    $name = [string]$row.Current.Name
    return [ordered]@{
        present        = $true
        accessibleName = $name
        selectPresent  = ($null -ne $select)
        selectEnabled  = ($null -ne $select -and $select.Current.IsEnabled)
        playPresent    = ($null -ne $play)
        playEnabled    = ($null -ne $play -and $play.Current.IsEnabled)
        playName       = $(if ($null -ne $play) { [string]$play.Current.Name } else { '' })
        currentChoice  = $name.Contains('current choice')
        heldByOther    = $name.Contains('held by ')
    }
}

function Invoke-CastingRowSelect {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $control = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    if ($null -eq $control) { throw "select control not found in casting row $VoiceId" }
    if (-not $control.Current.IsEnabled) { throw "select control is disabled for casting row $VoiceId" }
    Invoke-UiaElement -Element $control
}

# The reserved-voice refusal has one v4 surface: the row's select control is disabled and the
# row's spoken name states whose reservation refused it. The attempt records both plus whether
# the disabled control refused the invoke.
function Invoke-ReservedRowSelect {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $control = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    $result = [ordered]@{
        voiceId        = $VoiceId
        accessibleName = [string]$row.Current.Name
        selectPresent  = ($null -ne $control)
        selectDisabled = ($null -ne $control -and -not $control.Current.IsEnabled)
        invokeThrew    = $false
        invokeError    = ''
    }
    if ($null -eq $control) { return $result }
    try {
        Invoke-UiaElement -Element $control
        Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'reserved-voice invoke settle'
    } catch {
        $result.invokeThrew = $true
        $result.invokeError = $_.Exception.GetType().Name + ': ' + [string]$_.Exception.Message
    }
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

function Read-UiaText {
    param([IntPtr]$MainHwnd, [string]$Id)
    $element = Find-ElementById $MainHwnd $Id
    if ($null -eq $element) { return '' }
    $textPattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern, [ref]$textPattern) -and $null -ne $textPattern) {
        return ([string]$textPattern.DocumentRange.GetText(-1)).Trim()
    }
    return [string]$element.Current.Name
}

# Settled text reads use TextPattern because the app clears the Name property once a line
# settles, so a Name read cannot tell a settled line from a missing one.
function Read-ReadinessText {
    param([IntPtr]$MainHwnd)
    return (Read-UiaText $MainHwnd 'CastingReadiness')
}

# The screen's own report of the providers that contributed nothing on the last refresh.
function Read-CastingCatalogProblem {
    param([IntPtr]$MainHwnd)
    return (Read-UiaText $MainHwnd 'CastingCatalogProblem')
}

function Read-CastingFailureText {
    param([IntPtr]$MainHwnd)
    return (Read-UiaText $MainHwnd 'CastingFailure')
}

# A partial refresh names its failed provider here instead of raising a dialog, so the notice is
# observed as UIA text; an app dialog while waiting is still a failure.
function Wait-CastingCatalogProblem {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
    $last = @{ text = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 `
        -Description 'the catalog problem line to reach the expected state' `
        -Probe {
        $last.text = Read-CastingCatalogProblem $MainHwnd
        if (& $Predicate $last.text) { $last.text } else { $null }
    } -StateOf {
        param($value)
        "catalog problem line '$($last.text)'"
    }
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

# The character's preference editor is the selected-role strip's combo: selecting the role first
# retargets the strip, then the popup's items are realized only while it is expanded.
function Set-RolePreference {
    param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Choice)
    Select-RoleRow $MainHwnd $RoleAutoId
    $combo = Wait-ElementById $MainHwnd 'CastingSelectedRolePreference' -Seconds 10
    Set-UiaExpanded -Element $combo
    Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'preference popup realization settle'
    try {
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $Choice)
        $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
        if ($null -eq $item) { throw "preference choice '$Choice' not offered in the strip for $RoleAutoId" }
        Select-UiaItem -Element $item
    } finally {
        Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'preference collapse settle'
        try { Set-UiaExpanded -Element $combo -Collapse } catch {
            Write-Verbose "collapse cleanup only: $($_.Exception.Message)"
        }
    }
}
