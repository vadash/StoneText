<#
.SYNOPSIS
    The v4 casting proofs that CastingManual records and EdgePreview reuses: the Randomize rounds
    and their provenance, the keyboard path through a picker column, the preview hit/miss/stop
    sequence, the spoken names, and the Replace bar that stands in front of a book holding work.
    Each function appends its own evidence steps, so the flow stays a sequence of calls.
#>

function Import-BookThroughPicker {
    param([System.Windows.Automation.AutomationElement]$Window, [string]$FileNameStem, [string]$StepPrefix)
    Invoke-AppButton $Window 'ImportButton' | Out-Null
    Add-EvidenceStep -Steps $Steps -Step (@{ step = "$StepPrefix-import-button-invoked" })
    $dialogHwnd = [IntPtr](Wait-UiaCondition -Driver $driver `
            -Description "the 'Import EPUB' file dialog of process $($job.ProcessId)" `
            -Probe {
            $handle = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId)
            if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'file dialog not open' } else { 'file dialog open' }
        })
    $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $item = Wait-UiaCondition -Driver $driver -Description "book '$FileNameStem' in the file dialog" `
        -Probe {
        $liveDialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        $match = $null
        foreach ($candidate in $liveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
            if ($candidate.Current.Name -like "$FileNameStem*") { $match = $candidate; break }
        }
        $match
    } -StateOf {
        param($value)
        if ($null -eq $value) { "no list item named like '$FileNameStem*'" } else { Get-UiaElementState -Element $value }
    }
    Invoke-UiaElement -Element $item
    Add-EvidenceStep -Steps $Steps -Step (@{ step = "$StepPrefix-book-invoked"; name = [string]$item.Current.Name })
    Wait-UiaCondition -Driver $driver -Description "the file dialog to close after accepting '$FileNameStem'" `
        -Probe { [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -eq [IntPtr]::Zero } `
        -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
    $failureDialog = Wait-UiaDialog -Driver $driver -TimeoutSeconds 5 -Optional
    if ($null -ne $failureDialog) {
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $lines = @()
        foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
        throw ('Import failed in the UI: ' + ($lines -join ' | '))
    }
    Add-EvidenceStep -Steps $Steps -Step (@{ step = "$StepPrefix-dialog-accepted" })
}

#
# Invoke-CastingRandomizeProof
#
# One role's entry in the vector this proof reads and compares.
function Get-CastingProofRoleEntry {
    param($Roles, [string]$RoleId)
    return @($Roles | Where-Object { $_.roleId -eq $RoleId })[0]
}

function Invoke-CastingRandomizeProof {
    param([IntPtr]$MainHwnd, $Steps, [string]$NarratorId)
    # Randomize, first press: one press fills the characters, the only roles still holding no
    # manual choice, while the narrator, the unknown speaker, and both reserved fallback rows
    # keep the voices taken by hand. The static set is the four fixed role ids; every other
    # role id is a ranked character.
    $countBeforeFirst = Invoke-CastingRandomize $MainHwnd
    $firstCast = Wait-CastingRoleVector $MainHwnd {
        param($roles)
        $characters = @($roles | Where-Object { $_.roleId -notmatch 'narrator|unknown-speaker|fallback-' })
        $statics = @($roles | Where-Object { $_.roleId -match 'narrator|unknown-speaker|fallback-' })
        ($characters.Count -ge 1) -and
        (@($characters | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
        (@($characters | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0) -and
        (@($statics | Where-Object { $_.provenance -ne 'yours' }).Count -eq 0)
    }
    $firstState = Read-RandomizeState $MainHwnd
    # The spoken names while the automatic pass owns the characters: the assignment mark a
    # screen reader hears on those rows is the pass's own, beside the hand assignments.
    $autoNames = @()
    foreach ($roleId in (Get-RoleRowIds $MainHwnd)) {
        $state = Get-RoleRowState $MainHwnd $roleId
        if ([string]$state.provenance -eq 'auto') {
            $autoNames += [ordered]@{ roleId = $roleId; accessibleName = [string]$state.accessibleName }
        }
    }
    Add-EvidenceStep -Steps $Steps -Step (@{ step = 'accessible-auto'; roles = $autoNames })
    Add-EvidenceStep -Steps $Steps -Step (@{
            step             = 'randomize-first'
            countBeforePress = $countBeforeFirst
            countAfterPress  = $firstState.countText
            blockedText      = $firstState.blockedText
            rolesFilled      = @($firstCast | Where-Object { $_.roleId -notlike '*fallback*' -and $_.assignment -ne 'not chosen' }).Count
            roleCount        = @($firstCast | Where-Object { $_.roleId -notlike '*fallback*' }).Count
            provenances      = @($firstCast | ForEach-Object { $_.provenance })
            roles            = $firstCast
        })

    # Second press: the workflow opens round N+1, so the same inputs reproduce nothing and the
    # offered press says it will change the cast before it is pressed.
    $firstKey = Get-CastingRoleVectorKey $firstCast
    $countBeforeSecond = Invoke-CastingRandomize $MainHwnd
    $secondCast = Wait-CastingRoleVector $MainHwnd {
        param($roles) (Get-CastingRoleVectorKey $roles) -ne $firstKey
    }
    $secondKey = Get-CastingRoleVectorKey $secondCast
    $changedRoles = @()
    foreach ($role in $secondCast) {
        $before = Get-CastingProofRoleEntry $firstCast $role.roleId
        if ($null -eq $before -or $before.assignment -ne $role.assignment -or $before.provenance -ne $role.provenance) { $changedRoles += $role.roleId }
    }
    $secondState = Read-RandomizeState $MainHwnd
    Add-EvidenceStep -Steps $Steps -Step (@{
            step             = 'randomize-second'
            countBeforePress = $countBeforeSecond
            countAfterPress  = $secondState.countText
            castChanged      = ($firstKey -ne $secondKey)
            changedRoles     = $changedRoles
            roles            = $secondCast
        })

    # A manual choice never moves: the narrator takes the US voice by hand, then a third press
    # fills only the roles that still hold no manual choice.
    Select-RoleRow $MainHwnd $NarratorId
    $narratorPickerTitle = Wait-PickerTitle $MainHwnd 'Narrator'
    Invoke-CastingRowSelect $MainHwnd 'en-US-AriaNeural'
    $narratorState = Get-RoleRowState $MainHwnd $NarratorId
    $manualAssignment = Get-EdgeAssignmentLabel -VoiceId 'en-US-AriaNeural' -Gender 'F'
    $manualCast = Get-CastingRoleVector $MainHwnd
    $countBeforeManual = Invoke-CastingRandomize $MainHwnd
    $preservedCast = Wait-CastingRoleVector $MainHwnd {
        param($roles)
        $narrator = @($roles | Where-Object { $_.roleId -eq 'CastingRoleRow:narrator' })[0]
        $narrator.assignment -eq $manualAssignment -and $narrator.provenance -eq 'yours'
    }
    $movedRoles = @()
    foreach ($role in $preservedCast) {
        $before = Get-CastingProofRoleEntry $manualCast $role.roleId
        if ($null -eq $before -or $before.assignment -ne $role.assignment -or $before.provenance -ne $role.provenance) { $movedRoles += $role.roleId }
    }
    $preservedState = Read-RandomizeState $MainHwnd
    Add-EvidenceStep -Steps $Steps -Step (@{
            step                 = 'randomize-preserves-manual'
            pickerTitle          = $narratorPickerTitle
            manualRole           = $NarratorId
            manualAssignment     = [string]$narratorState.assignment
            manualProvenance     = [string]$narratorState.provenance
            countBeforePress     = $countBeforeManual
            countAfterPress      = $preservedState.countText
            keptManualChoice     = ((@($preservedCast | Where-Object { $_.roleId -eq $NarratorId })[0].assignment) -eq $manualAssignment)
            manualProvenanceHeld = ((@($preservedCast | Where-Object { $_.roleId -eq $NarratorId })[0].provenance) -eq 'yours')
            otherRolesMoved      = @($movedRoles | Where-Object { $_ -ne $NarratorId })
            roles                = $preservedCast
        })
}

#
# Select-UnassignedEdgeVoice
#
function Select-UnassignedEdgeVoice {
    param([IntPtr]$MainHwnd, [string[]]$CatalogIds, $Roles)
    # The cast's own rendered labels name the voices randomize already took, so a candidate is
    # free only when no role assignment ends with its display name. The live catalog has no
    # voice-to-gender map here; the match only needs the persona the picker row shows.
    $assignedLabels = @($Roles | ForEach-Object { [string]$_.assignment })
    foreach ($candidate in @($CatalogIds | Where-Object { $_ -match '^en-US-' })) {
        $displayName = Get-PickerDisplayName $MainHwnd $candidate
        if ($displayName -and @($assignedLabels | Where-Object { $_ -like "*Edge-$displayName" }).Count -eq 0) {
            return [pscustomobject]@{ VoiceId = $candidate; DisplayName = $displayName }
        }
    }
    return $null
}

#
# Invoke-CastingKeyboardProof
#
function Invoke-CastingKeyboardProof {
    param([IntPtr]$MainHwnd, $Steps, [string]$RoleId, [string]$RoleName)
    # Keyboard: the arrows move between the column's rows, Space starts and stops the focused
    # row's preview, and Enter takes that row's voice for the active role. The focused control is
    # the row's assign button, which is where the column's own key handling leaves focus.
    Set-FilterToggle $MainHwnd 'CastingFilterOtherAccents' $true
    Set-FixtureMode 'mixed' -StepName 'fixture-mode-set-mixed'
    $keyboardSynthLog = Set-FixtureSynthesisMode 'synthesize-mp3'
    $null = Wait-CastingRows $MainHwnd { param($ids) @($ids -contains 'en-AU-NatashaNeural') }
    Select-RoleRow $MainHwnd $RoleId
    $keyboardPickerTitle = Wait-PickerTitle $MainHwnd $RoleName
    $focusFirst = Set-CastingRowFocus $MainHwnd 'en-AU-NatashaNeural'
    Send-WindowKey $MainHwnd -Key 'Down'
    $focusAfterDown = ''
    $moved = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 10 -Optional `
        -Description 'the Down key to move keyboard focus to another picker row' -Probe {
        $focusAfterDown = Get-PickerFocusVoiceId $MainHwnd
        if ($focusAfterDown -and $focusAfterDown -ne 'en-AU-NatashaNeural') { $focusAfterDown } else { $null }
    } -StateOf { param($value) "focused picker row '$(Get-PickerFocusVoiceId $MainHwnd)'" }
    if ($null -eq $moved) { throw 'the Down key did not move keyboard focus inside the picker column.' }
    $focusedVoiceId = [string]$moved
    Send-WindowKey $MainHwnd -Key 'Space'
    $spacePlayLabels = Watch-CastingRowPlay $MainHwnd $focusedVoiceId { param($state) $null -ne $state -and $state.playName -like 'Stop *' } -TimeoutSeconds 60
    $liveAfterSpace = Read-LiveRegionName $MainHwnd
    Send-WindowKey $MainHwnd -Key 'Space'
    $spaceStopLabels = Watch-CastingRowPlay $MainHwnd $focusedVoiceId { param($state) $null -ne $state -and $state.playName -like 'Play *' } -TimeoutSeconds 30
    Send-WindowKey $MainHwnd -Key 'Enter'
    $keyboardDisplayName = Get-PickerDisplayName $MainHwnd $focusedVoiceId
    $keyboardAssignment = Wait-RoleAssignmentLike $MainHwnd $RoleId "*Edge-$keyboardDisplayName"
    Add-EvidenceStep -Steps $Steps -Step (@{
            step                 = 'keyboard'
            activeRole           = $RoleId
            pickerTitle          = $keyboardPickerTitle
            focusedFirst         = $focusFirst
            focusedAfterDown     = $focusedVoiceId
            spacePlayLabels      = @($spacePlayLabels)
            spaceStopLabels      = @($spaceStopLabels)
            liveRegion           = $liveAfterSpace
            assignmentAfterEnter = $keyboardAssignment
            fixtureSynthLog      = @(Read-FixtureCatalogLog -Path $keyboardSynthLog)
        })
    return $focusedVoiceId
}

#
# Invoke-CastingPreviewProof
#
function Invoke-CastingPreviewProof {
    param([IntPtr]$MainHwnd, $Steps)
    # Preview: the cache is filled by the warm-up for the providers whose last read succeeded, so
    # an Edge voice is a miss (the fixture answers Edge synthesis only in its mixed mode) and its
    # second press is a hit. A miss shows Preparing; a hit plays at once; a press on the playing
    # voice stops it and announces nothing.
    # The miss's synthesis is deliberately the slow fixture mode, so the Preparing label the
    # screen shows while the recording lands is sustained long enough to be observed rather than
    # raced: the label is a state of the screen, not a timing accident.
    $previewVoiceId = 'en-GB-RyanNeural'
    $previewSynthLog = Set-FixtureSynthesisMode 'synthesize-slow'
    $missLabels = $null
    Invoke-CastingRowPlay $MainHwnd $previewVoiceId
    $missLabels = Watch-CastingRowPlay $MainHwnd $previewVoiceId { param($state) $null -ne $state -and $state.playName -like 'Stop *' } -TimeoutSeconds 60
    $liveAfterMiss = Read-LiveRegionName $MainHwnd
    Add-EvidenceStep -Steps $Steps -Step (@{
            step              = 'preview-miss'
            voiceId           = $previewVoiceId
            labels            = @($missLabels)
            preparingObserved = (@($missLabels) -contains 'Preparing')
            playingObserved   = (@($missLabels) -contains 'Stop')
            liveRegion        = $liveAfterMiss
            fixtureSynthLog   = @(Read-FixtureCatalogLog -Path $previewSynthLog)
        })

    $labelBeforeStop = Get-CastingRowPlayLabel $MainHwnd $previewVoiceId
    if ($labelBeforeStop -ne 'Stop') { throw "the preview was not playing when the stop press was sent (label '$labelBeforeStop')." }
    $liveBeforeStop = Read-LiveRegionName $MainHwnd
    Invoke-CastingRowPlay $MainHwnd $previewVoiceId
    $stopLabels = Watch-CastingRowPlay $MainHwnd $previewVoiceId { param($state) $null -ne $state -and $state.playName -like 'Play *' } -TimeoutSeconds 30
    $liveAfterStop = Read-LiveRegionName $MainHwnd
    Add-EvidenceStep -Steps $Steps -Step (@{
            step           = 'preview-stop'
            voiceId        = $previewVoiceId
            playingBefore  = $labelBeforeStop
            labels         = @($stopLabels)
            stopped        = (@($stopLabels) -contains 'Play')
            liveBeforeStop = $liveBeforeStop
            liveAfterStop  = $liveAfterStop
        })

    Set-FixtureSynthesisMode 'synthesize-mp3' | Out-Null
    Invoke-CastingRowPlay $MainHwnd $previewVoiceId
    $hitLabels = Watch-CastingRowPlay $MainHwnd $previewVoiceId { param($state) $null -ne $state -and $state.playName -like 'Stop *' } -TimeoutSeconds 30
    Add-EvidenceStep -Steps $Steps -Step (@{
            step              = 'preview-hit'
            voiceId           = $previewVoiceId
            labels            = @($hitLabels)
            preparingObserved = (@($hitLabels) -contains 'Preparing')
            playingObserved   = (@($hitLabels) -contains 'Stop')
        })
    Invoke-CastingRowPlay $MainHwnd $previewVoiceId
    $null = Watch-CastingRowPlay $MainHwnd $previewVoiceId { param($state) $null -ne $state -and $state.playName -like 'Play *' } -TimeoutSeconds 30
}

#
# Read-CastingAccessibleProof
#
function Read-CastingAccessibleProof {
    param([IntPtr]$MainHwnd, $Steps, [string]$NarratorId, [string]$RoleId, [string]$CharacterVoiceId)
    # The accessible names the screen speaks: each role row's name carries its assignment, how
    # that assignment was chosen, and the character's preference with its source; a picker row's
    # name names the role that holds the voice; the window's one live region carries the readiness
    # sentence the last transition announced.
    Select-RoleRow $MainHwnd $NarratorId
    Wait-PickerTitle $MainHwnd 'Narrator' | Out-Null
    $roleNames = @()
    foreach ($roleId in (Get-RoleRowIds $MainHwnd)) {
        $state = Get-RoleRowState $MainHwnd $roleId
        $roleNames += [ordered]@{ roleId = $roleId; accessibleName = [string]$state.accessibleName; provenance = [string]$state.provenance }
    }
    $characterVoiceRow = Get-CastingRowState $MainHwnd $CharacterVoiceId
    $narratorVoiceRow = Get-CastingRowState $MainHwnd 'en-US-AriaNeural'
    Add-EvidenceStep -Steps $Steps -Step (@{
            step             = 'accessible-names'
            roles            = $roleNames
            holderRow        = @{ voiceId = $CharacterVoiceId; accessibleName = [string]$characterVoiceRow.accessibleName; selectEnabled = [bool]$characterVoiceRow.selectEnabled }
            currentChoiceRow = @{ voiceId = 'en-US-AriaNeural'; accessibleName = [string]$narratorVoiceRow.accessibleName; currentChoice = [bool]$narratorVoiceRow.currentChoice }
            liveRegion       = (Read-LiveRegionName $MainHwnd)
            readiness        = (Read-ReadinessText $MainHwnd)
        })
}

#
# Invoke-CastingReplaceProof
#
function Invoke-CastingReplaceProof {
    param($Window, [IntPtr]$MainHwnd, $Steps, [string]$ReplacementPath, $NonCharacterRoleIds)
    # The Replace bar belongs to Book; the cast it must leave alone lives on Casting. The unchanged
    # proof reads the vector there and returns to Book with the bar still staged.
    function Read-CastKey {
        Invoke-RailEntry $MainHwnd 'RailCasting' 'CastingHeader' | Out-Null
        $key = Get-CastingRoleVectorKey (Get-CastingRoleVector $MainHwnd)
        Invoke-RailEntry $MainHwnd 'RailBook' 'ImportButton' | Out-Null
        return $key
    }

    # Replace: with a cast in place, the Import button stages the Replace bar instead of clearing
    # the work. It names the live book and the staged file, and nothing is cleared until Replace.
    $castBeforeReplace = Get-CastingRoleVector $MainHwnd
    # The static roles keep their remembered voices across an import; capture that subset so the
    # accepted replace proves the book-owned characters were dropped and the remembered voices
    # survived, instead of demanding an empty cast the app no longer builds.
    $staticKeyBeforeReplace = Get-CastingRoleVectorKey @($castBeforeReplace | Where-Object { $_.roleId -in $NonCharacterRoleIds })
    Invoke-RailEntry $MainHwnd 'RailBook' 'ImportButton' | Out-Null
    Import-BookThroughPicker $Window 'casting-automatic' 'replace'
    $stagedText = Wait-ReplaceBarText $MainHwnd { param($text) $text -match 'Replace ".*" with "casting-automatic\.epub"' }
    Add-EvidenceStep -Steps $Steps -Step (@{
            step            = 'replace-staged'
            entry           = 'Import button through the OS picker'
            barText         = $stagedText
            namesLiveBook   = ($stagedText -match 'alice-tome1\.epub')
            namesStagedBook = ($stagedText -match 'casting-automatic\.epub')
            reviewStatus    = (Read-ElementName $MainHwnd 'RailReviewStatus')
            castUnchanged   = ((Read-CastKey) -eq (Get-CastingRoleVectorKey $castBeforeReplace))
        })

    Invoke-ButtonById $MainHwnd 'ReplaceDismissButton'
    $barGone = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 10 `
        -Description 'the Replace bar to clear after Not now' -Probe {
        [string]::IsNullOrEmpty((Read-ReplaceBarText $MainHwnd))
    } -StateOf { param($value) "replace bar '$(Read-ReplaceBarText $MainHwnd)'" }
    Add-EvidenceStep -Steps $Steps -Step (@{
            step          = 'replace-dismissed'
            barCleared    = [bool]$barGone
            barText       = (Read-ReplaceBarText $MainHwnd)
            reviewStatus  = (Read-ElementName $MainHwnd 'RailReviewStatus')
            castUnchanged = ((Read-CastKey) -eq (Get-CastingRoleVectorKey $castBeforeReplace))
        })

    # A drop is the same request: it stages the bar too rather than clearing the cast.
    $restageOutcome = Send-FileDrop $MainHwnd $ReplacementPath
    $restagedText = Wait-ReplaceBarText $MainHwnd { param($text) $text -match 'Replace ".*" with "casting-automatic\.epub"' }
    Add-EvidenceStep -Steps $Steps -Step (@{
            step            = 'replace-restaged-by-drop'
            mechanism       = $restageOutcome
            barText         = $restagedText
            namesLiveBook   = ($restagedText -match 'alice-tome1\.epub')
            namesStagedBook = ($restagedText -match 'casting-automatic\.epub')
            castUnchanged   = ((Read-CastKey) -eq (Get-CastingRoleVectorKey $castBeforeReplace))
        })

    # Replace imports the staged book: the bar clears, the analysis and the cast reset to the new
    # book, and the Analyze gate is open again for it.
    Invoke-ButtonById $MainHwnd 'ReplaceButton'
    $replacedStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 120 `
        -Description 'the replaced book to import and the Review screen to hold no characters' -Probe {
        $status = Read-ElementName $MainHwnd 'RailReviewStatus'
        $book = Read-ElementName $MainHwnd 'RailBookStatus'
        if ($status -eq 'No characters' -and [string]::IsNullOrEmpty((Read-ReplaceBarText $MainHwnd)) -and $book -match '^\d+ of \d+ chapters included$') {
            [ordered]@{ bookStatus = $book; reviewStatus = $status }
        } else {
            $null
        }
    } -StateOf {
        param($value)
        "book '$(Read-ElementName $MainHwnd 'RailBookStatus')', review '$(Read-ElementName $MainHwnd 'RailReviewStatus')', bar '$(Read-ReplaceBarText $MainHwnd)'"
    }
    $analyzeAfterReplace = Find-ElementById $MainHwnd 'AnalyzeButton'
    Invoke-RailEntry $MainHwnd 'RailCasting' 'CastingHeader' | Out-Null
    $rolesAfterReplace = Get-RoleRowIds $MainHwnd
    $readinessAfterReplace = Read-ReadinessText $MainHwnd
    $staticKeyAfterReplace = Get-CastingRoleVectorKey @($rolesAfterReplace | Where-Object { $_ -in $NonCharacterRoleIds } | ForEach-Object {
            $state = Get-RoleRowState $MainHwnd $_
            [ordered]@{ roleId = $_; assignment = [string]$state.assignment; provenance = [string]$state.provenance }
        })
    Add-EvidenceStep -Steps $Steps -Step (@{
            step              = 'replace-accepted'
            entry             = 'Replace button'
            barCleared        = [string]::IsNullOrEmpty((Read-ReplaceBarText $MainHwnd))
            bookStatus        = [string]$replacedStatus.bookStatus
            reviewStatus      = [string]$replacedStatus.reviewStatus
            analyzeEnabled    = ($null -ne $analyzeAfterReplace -and $analyzeAfterReplace.Current.IsEnabled)
            readiness         = $readinessAfterReplace
            roleRowIds        = $rolesAfterReplace
            characterRowsGone = (@($rolesAfterReplace | Where-Object { $_ -notin $NonCharacterRoleIds }).Count -eq 0)
            castReset         = ($staticKeyAfterReplace -eq $staticKeyBeforeReplace)
        })
}
