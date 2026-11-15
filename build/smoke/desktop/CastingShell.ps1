<#
.SYNOPSIS
    The v4 shell's screen, drop, replace, Randomize, preview, warm-up, and keyboard reads: the
    parts of the casting page that live outside the role list and picker rows.
#>

function Read-ElementName {
    param([IntPtr]$MainHwnd, [string]$Id)
    $element = Find-ElementById $MainHwnd $Id
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}

function Read-ConversionFailureText {
    param([IntPtr]$MainHwnd)
    return (Read-ElementName $MainHwnd 'ConversionFailure')
}

# The window's one live region: the latest sentence the screen announced.
function Read-LiveRegionName {
    param([IntPtr]$MainHwnd)
    return (Read-ElementName $MainHwnd 'CastingLiveRegion')
}

function Read-ImportFailureText {
    param([IntPtr]$MainHwnd)
    return (Read-ElementName $MainHwnd 'ImportFailure')
}

# The rail: one button per screen, each with its own status line, and the lock mark and its one
# reason line while a conversion holds the book. A screen's marker is the element only that
# screen renders, so the active screen is what the UIA tree shows, never what was clicked.
function Invoke-RailEntry {
    param([IntPtr]$MainHwnd, [string]$RailId, [string]$MarkerId, [int]$Seconds = 20)
    Invoke-ButtonById $MainHwnd $RailId -Seconds $Seconds
    $null = Wait-ElementById $MainHwnd $MarkerId -Seconds $Seconds
    Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'rail content swap settle'
    $present = @()
    foreach ($candidate in @('ImportButton', 'RenameReviewButton', 'CarryOverHeader', 'CastingHeader', 'StartConvertingButton')) {
        if ($candidate -eq $MarkerId) { continue }
        if ($null -ne (Find-ElementById $MainHwnd $candidate)) { $present += $candidate }
    }
    return [ordered]@{ rail = $RailId; marker = $MarkerId; otherScreenMarkers = $present }
}

function Read-RailState {
    param([IntPtr]$MainHwnd)
    return [ordered]@{
        bookStatus       = (Read-ElementName $MainHwnd 'RailBookStatus')
        reviewStatus     = (Read-ElementName $MainHwnd 'RailReviewStatus')
        castingStatus    = (Read-ElementName $MainHwnd 'RailCastingStatus')
        conversionStatus = (Read-ElementName $MainHwnd 'RailConversionStatus')
        bookLocked       = ($null -ne (Find-ElementById $MainHwnd 'RailBookLock'))
        reviewLocked     = ($null -ne (Find-ElementById $MainHwnd 'RailReviewLock'))
        castingLocked    = ($null -ne (Find-ElementById $MainHwnd 'RailCastingLock'))
        lockReason       = (Read-ElementName $MainHwnd 'RailLockReason')
    }
}

# The Replace bar's one line, naming the live book and the staged file.
function Read-ReplaceBarText {
    param([IntPtr]$MainHwnd)
    return (Read-ElementName $MainHwnd 'ReplaceBarText')
}

function Wait-ReplaceBarText {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate, [int]$Seconds = 15)
    $last = @{ text = '' }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds $Seconds `
        -Description 'the Replace bar to name the staged book' -Probe {
        $last.text = Read-ReplaceBarText $MainHwnd
        if (& $Predicate $last.text) { $last.text } else { $null }
    } -StateOf {
        param($value)
        "replace bar '$($last.text)'"
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected failure dialog while staging a replacement: ' + ($failureLines -join ' | ')) }
    }
}

# The whole role list as one value: every row's assignment, its provenance mark, and its spoken
# name. A cast comparison is a comparison of this vector; the provenance is what tells an
# automatic fill from the user's own choice.
function Get-CastingRoleVector {
    param([IntPtr]$MainHwnd)
    $roles = @()
    foreach ($roleId in (Get-RoleRowIds $MainHwnd)) {
        $state = Get-RoleRowState $MainHwnd $roleId
        if ($null -eq $state) { continue }
        $roles += [ordered]@{
            roleId         = $roleId
            assignment     = [string]$state.assignment
            provenance     = [string]$state.provenance
            accessibleName = [string]$state.accessibleName
        }
    }
    return , $roles
}

function Get-CastingRoleVectorKey {
    param($Roles)
    return (@($Roles) | ForEach-Object { '{0}={1}|{2}' -f $_.roleId, $_.assignment, $_.provenance } | Sort-Object) -join "`n"
}

# Settles when the whole role vector satisfies the predicate on two consecutive reads, so a
# transient mid-fill sample can never be recorded as the cast.
function Wait-CastingRoleVector {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
    $last = @{ roles = @() }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -RequiredReads 2 `
        -Description 'the cast role vector to settle into the expected state' `
        -StableKey { param($roles) Get-CastingRoleVectorKey $roles } `
        -Probe {
        $last.roles = Get-CastingRoleVector $MainHwnd
        if (& $Predicate $last.roles) { return , $last.roles }
        return @()
    } -StateOf {
        param($value)
        'roles: ' + ((@($last.roles) | ForEach-Object { '{0}={1}|{2}' -f $_.roleId, $_.assignment, $_.provenance }) -join ', ')
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
    }
}

# Presses Randomize only when the press says it would change the cast; the count text is read
# before and after so the step shows what the press promised and what it did.
function Invoke-CastingRandomize {
    param([IntPtr]$MainHwnd, [int]$Seconds = 20)
    $seen = @{ element = $null; text = '' }
    $button = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds $Seconds `
        -Description 'the Randomize press to become available' -Probe {
        $candidate = Find-ElementById $MainHwnd 'CastingRandomizeButton'
        $seen.element = $candidate
        $seen.text = Read-ElementName $MainHwnd 'CastingAutoCastCount'
        if ($null -ne $candidate -and $candidate.Current.IsEnabled) { $candidate } else { $null }
    } -StateOf {
        param($value)
        if ($null -eq $seen.element) { 'randomize press not found' } else { "randomize enabled=$($seen.element.Current.IsEnabled), count text '$($seen.text)'" }
    }
    $before = Read-ElementName $MainHwnd 'CastingAutoCastCount'
    Invoke-UiaElement -Element $button
    return $before
}

function Read-RandomizeState {
    param([IntPtr]$MainHwnd)
    $button = Find-ElementById $MainHwnd 'CastingRandomizeButton'
    return [ordered]@{
        countText   = (Read-ElementName $MainHwnd 'CastingAutoCastCount')
        blockedText = (Read-ElementName $MainHwnd 'CastingAutoCastBlocked')
        enabled     = ($null -ne $button -and $button.Current.IsEnabled)
    }
}

# The name filter narrows the offered rows to a name or accent substring and stays until cleared.
function Set-CastingNameFilter {
    param([IntPtr]$MainHwnd, [string]$Value)
    $box = Wait-ElementById $MainHwnd 'CastingNameFilter'
    Set-UiaValue -Element $box -Value $Value
    Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'name filter rebuild settle'
}

function Read-CastingNameFilter {
    param([IntPtr]$MainHwnd)
    $box = Find-ElementById $MainHwnd 'CastingNameFilter'
    if ($null -eq $box) { return '' }
    try {
        return [string]($box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value)
    } catch {
        return ''
    }
}

function Clear-CastingNameFilter {
    param([IntPtr]$MainHwnd)
    Invoke-ButtonById $MainHwnd 'CastingNameFilterClear'
    Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'name filter clear settle'
}

# The play control's own label, which is what the row says it is doing right now.
function Get-CastingRowPlayLabel {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $state = Get-CastingRowState $MainHwnd $VoiceId
    if ($null -eq $state) { return '' }
    return (([string]$state.playName) -split ' ', 2)[0]
}

function Invoke-CastingRowPlay {
    param([IntPtr]$MainHwnd, [string]$VoiceId)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $playCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowPlay')
    $play = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $playCondition)
    if ($null -eq $play) { throw "play control not found in casting row $VoiceId" }
    if (-not $play.Current.IsEnabled) { throw "play control is disabled for casting row $VoiceId" }
    Invoke-UiaElement -Element $play
}

# Watches one row's play label until the predicate accepts its state, returning every label the
# row showed in order: that sequence is how a hit (no Preparing) is told from a miss (Preparing
# then Stop). A label that does not change is recorded once.
function Watch-CastingRowPlay {
    param([IntPtr]$MainHwnd, [string]$VoiceId, [scriptblock]$Predicate, [int]$TimeoutSeconds = 60)
    $labels = New-Object System.Collections.Generic.List[string]
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $state = Get-CastingRowState $MainHwnd $VoiceId
        $label = if ($null -ne $state) { (([string]$state.playName) -split ' ', 2)[0] } else { '' }
        if ($labels.Count -eq 0 -or $labels[$labels.Count - 1] -ne $label) { $labels.Add($label) }
        if (& $Predicate $state) { return , @($labels) }
        Start-Sleep -Milliseconds 120
    }
    throw "the play control of row '$VoiceId' never reached the expected state; labels seen: $(@($labels) -join ' -> ')"
}

# The startup catalog read's settlement, read where it renders: the rail moves to Casting
# for the reads and back to Book afterwards, so the drop and gate reads after keep the page
# they need. The refresh control is enabled again with an empty catalog-problem line and no
# casting failure line; the removed bottom line is never read. A failed read names itself
# through the failure element instead of ending the wait on the timeout.
function Wait-WarmupProgress {
    param([IntPtr]$MainHwnd, [int]$Seconds = 120)
    $last = @{ refreshEnabled = $false; problem = ''; failure = ''; readiness = '' }
    $null = Invoke-RailEntry $MainHwnd 'RailCasting' 'CastingHeader'
    try {
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 500 -TimeoutSeconds $Seconds `
            -Description 'the startup catalog read to settle on the Casting screen' -Probe {
            $refresh = Find-ElementById $MainHwnd 'CastingRefreshButton'
            $last.refreshEnabled = ($null -ne $refresh -and [bool]$refresh.Current.IsEnabled)
            $last.problem = Read-CastingCatalogProblem $MainHwnd
            $last.failure = Read-ElementName $MainHwnd 'CastingFailure'
            $last.readiness = Read-ReadinessText $MainHwnd
            if ($last.refreshEnabled -and $last.problem -eq '' -and $last.failure -eq '') {
                [ordered]@{ readinessText = $last.readiness; catalogProblem = ''; failureText = '' }
            } else {
                $null
            }
        } -StateOf {
            param($value)
            "refresh enabled=$($last.refreshEnabled), problem='$($last.problem)', failure='$($last.failure)', readiness='$($last.readiness)'"
        }
    } finally {
        $null = Invoke-RailEntry $MainHwnd 'RailBook' 'ImportButton'
    }
}

# ---------------- Keyboard operation of one picker column. ----------------

# Which picker row's select control holds keyboard focus right now, as its voice id; empty when
# focus is elsewhere. The focused control is the row's assign button, which is where the column's
# arrow keys land.
function Get-PickerFocusVoiceId {
    param([IntPtr]$MainHwnd)
    $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    if ($null -eq $live) { return '' }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if ([string]$element.Current.AutomationId -ne 'CastingRowSelect') { continue }
            if (-not $element.Current.HasKeyboardFocus) { continue }
        } catch {
            continue
        }
        $node = $element
        for ($depth = 0; $depth -lt 8 -and $null -ne $node; $depth++) {
            $nodeId = ''
            try { $nodeId = [string]$node.Current.AutomationId } catch { $nodeId = '' }
            if ($nodeId -like 'CastingRow:*') { return $nodeId.Substring('CastingRow:'.Length) }
            $node = $walker.GetParent($node)
        }
        return ''
    }
    return ''
}

# Puts keyboard focus on one row's select control and proves it landed there: the column's key
# handling reads the focused row, so focus is the precondition every key step proves.
function Set-CastingRowFocus {
    param([IntPtr]$MainHwnd, [string]$VoiceId, [int]$Seconds = 10)
    $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
    $control = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    if ($null -eq $control) { throw "select control not found in casting row $VoiceId" }
    if (-not $control.Current.IsEnabled) { throw "select control is disabled for casting row $VoiceId, so it cannot take focus" }
    $control.SetFocus()
    $last = @{ focused = '' }
    $focused = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds $Seconds -Optional `
        -Description "the select control of row '$VoiceId' to hold keyboard focus" -Probe {
        $last.focused = Get-PickerFocusVoiceId $MainHwnd
        if ($last.focused -eq $VoiceId) { $last.focused } else { $null }
    } -StateOf {
        param($value)
        "focused picker row '$($last.focused)'"
    }
    if ($null -eq $focused) { throw "keyboard focus never landed on the select control of row '$VoiceId'." }
    return $focused
}

# ---------------- Fixture preview synthesis. ----------------

# The staged dispatcher reads its synthesize mode from this control file at each one-shot spawn
# when it runs in 'mixed' mode, and appends one line per MP3-mode synthesis to the log beside it.
# Truncating the log makes "this preview was synthesized" a fact of this run, not an earlier one.
function Set-FixtureSynthesisMode {
    param([ValidateSet('synthesize-mp3', 'synthesize-slow')] [string]$Mode)
    $directory = Split-Path -Parent $job.WorkerModeFile
    Set-Content -Path (Join-Path $directory 'smoke-synth-mode.txt') -Value $Mode -Encoding Ascii
    $log = Join-Path $directory 'smoke-synth-log.txt'
    Set-Content -Path $log -Value '' -Encoding Ascii -NoNewline
    return $log
}
