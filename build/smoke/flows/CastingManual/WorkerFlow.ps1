<#
.SYNOPSIS
    CastingManual worker phase: the real offline analysis, the manual cast through the
    picker and the assignment modal, the accent filter sweeps, and the catalog outage
    refresh, all observed through UI Automation on the scenario's ghost desktop.
#>

function Invoke-CastingManualWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    # The casting-phase UIA helpers (Find-ElementById through Set-FixtureMode) stay
    # at harness worker scope, shared with the CastingAutomatic scenario.

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-main-empty'
    Import-EpubThroughPicker $window $job.BookStem

    # Narrator and unknown speaker exist before any analysis; no character yet.
    $readyBefore = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-analysis'; text = $readyBefore })

    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = Wait-WorkerPythonAlive
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

    # Wait for the ranked review to stabilize (two identical reads), then merge
    # every character row into one so the cast is completable with the fixture's
    # five assignable voices regardless of how many rows the model ranked.
    $reviewState = @{ previousRows = '' }
    $rows = Wait-UiaCondition -Driver $driver -PollMilliseconds 3000 `
        -Description 'the review rows to stabilize after analysis' `
        -Probe {
        $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
        $names = Get-ReviewRowsOnce $liveWindow
        $joined = $names -join "`n"
        if ($names.Count -ge 1 -and $joined -eq $reviewState.previousRows) { return , $names }
        $reviewState.previousRows = $joined
        return @()
    } -StateOf {
        param($value)
        "last review rows '$((@($reviewState.previousRows -split "`n") | Where-Object { $_ }) -join ' | ')'"
    }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; rows = $rows })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-review-rows'

    $analysisRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-row-state'; count = $analysisRows.Count })
    $mergedRows = $analysisRows
    if ($analysisRows.Count -ge 2) {
        foreach ($row in $analysisRows) { Set-ReviewRowSelected $mainHwnd $row.rowId $true }
        $gates = Wait-EditButtonState $mainHwnd $false $true
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'merge-gates'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })
        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
        $mergedRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -eq 1 }
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step       = 'review-merged'
            rowsBefore = $analysisRows.Count
            rowsAfter  = $mergedRows.Count
            survivorId = $(if ($mergedRows.Count -ge 1) { [string]$mergedRows[0].characterId } else { '' })
        })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone 90) })

    # The cast: narrator + unknown speaker always, the two reserved fallback rows, then the
    # merged survivor as the only character role.
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $nonCharacterRoleIds = @($narratorId, $unknownId, 'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $roleLast = @{ ids = @() }
    $roleIds = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
        -Description 'the cast role rows to include one character' `
        -Probe {
        $roleLast.ids = Get-RoleRowIds $mainHwnd
        $candidates = @($roleLast.ids | Where-Object { $_ -notin $nonCharacterRoleIds })
        if ($candidates.Count -ge 1) { return , $roleLast.ids }
        return @()
    } -StateOf {
        param($value)
        "role rows: $(@($roleLast.ids) -join ', ')"
    }
    $characterId = @($roleIds | Where-Object { $_ -notin $nonCharacterRoleIds })[0]
    # The role row's label text does not surface as a UIA Name; the merged
    # survivor's display name is the same workflow value the picker title shows.
    $characterName = if ($mergedRows.Count -ge 1 -and $mergedRows[0].parsed) { [string]$mergedRows[0].parsed.name } else { '' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRowId = $characterId; characterName = $characterName })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-roles'

    $readyNoCatalog = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-catalog'; text = $readyNoCatalog })

    Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0 }
    Add-EvidenceStep -Steps $steps -Step (@{
            step       = 'catalog-fresh'
            uiVoiceIds = $freshIds
            readiness  = (Read-ReadinessText $mainHwnd)
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-catalog-fresh'

    # The assignment modal is the character list over the same view model: the merged
    # character appears as one row in the frozen order, and that row's Assign button makes
    # the character the picker's target and closes the window. The voice itself still lands
    # through the picker, never through the modal. The modal is opened while the picker is
    # still on the narrator, so the retarget is visible in the title.
    $characterModalId = 'CastingModalRow:' + $characterId.Substring('CastingRoleRow:'.Length)
    $pickerElementBefore = Find-ElementById $mainHwnd 'CastingPickerTitle'
    $pickerBeforeModal = if ($null -ne $pickerElementBefore) { [string]$pickerElementBefore.Current.Name } else { '' }
    $modal = Open-CastingModal $mainHwnd
    $modalHwnd = [IntPtr]$modal.Current.NativeWindowHandle
    [void](Wait-ElementById $modalHwnd $characterModalId -Seconds 15)
    $modalRowIds = Get-CastingModalRowIds $modalHwnd
    $modalRowTexts = Get-CastingModalRowTexts $modalHwnd $characterModalId
    Save-UiaScreenshot -Driver $driver -Element $modal -Name 'casting-modal-rows'
    Invoke-CastingModalAssign $modalHwnd $characterModalId
    $modalClosed = Wait-CastingModalClosed $modalHwnd
    $pickerAfterModal = Wait-PickerTitle $mainHwnd $characterName
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'modal-assignment'
            rowIds             = $modalRowIds
            castCharacterRowId = $characterModalId
            castCharacterName  = $characterName
            rowTexts           = $modalRowTexts
            closed             = $modalClosed
            pickerTitleBefore  = $pickerBeforeModal
            pickerTitleAfter   = $pickerAfterModal
        })

    # Narrator takes the US voice.
    Select-RoleRow $mainHwnd $narratorId
    $pickerTitle = Wait-PickerTitle $mainHwnd 'Narrator'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-picker'; title = $pickerTitle })
    Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
    $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId 'en-US-AriaNeural (edge)'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; assignment = $narratorAssignment })

    # Unknown speaker takes the UK male voice.
    Select-RoleRow $mainHwnd $unknownId
    $pickerTitle = Wait-PickerTitle $mainHwnd 'Unknown speaker'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-picker'; title = $pickerTitle })
    Invoke-CastingRowSelect $mainHwnd 'en-GB-RyanNeural'
    $unknownAssignment = Wait-RoleAssignment $mainHwnd $unknownId 'en-GB-RyanNeural (edge)'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; assignment = $unknownAssignment })

    # The two reserved fallback rows take the offline voice each one reserves: the first English
    # Phonon catalogue row of the row's gender, read from the staged runtime the app itself reads,
    # so the scenario names no voice id of its own. Readiness counts the fallback rows like any
    # other role, so the cast cannot read ready until they hold theirs.
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -Gender 'male'
    Select-RoleRow $mainHwnd $fallbackFemaleId
    Wait-PickerTitle $mainHwnd 'Edge fallback female' | Out-Null
    Invoke-CastingRowSelect $mainHwnd $fallbackFemaleVoiceId
    $fallbackFemaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackFemaleId "$fallbackFemaleVoiceId (phonon)"
    Select-RoleRow $mainHwnd $fallbackMaleId
    Wait-PickerTitle $mainHwnd 'Edge fallback male' | Out-Null
    Invoke-CastingRowSelect $mainHwnd $fallbackMaleVoiceId
    $fallbackMaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackMaleId "$fallbackMaleVoiceId (phonon)"
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'fallback-assigned'
            femaleVoiceId    = $fallbackFemaleVoiceId
            femaleAssignment = $fallbackFemaleAssignment
            maleVoiceId      = $fallbackMaleVoiceId
            maleAssignment   = $fallbackMaleAssignment
            distinctVoices   = ($fallbackFemaleVoiceId -ne $fallbackMaleVoiceId)
        })

    # Reservation: a fallback row's voice is the one hold the picker refuses. With the unknown
    # speaker active, the female fallback's Phonon voice reads crossed out and its select control
    # disabled, and the container-level attempt still moves the list selection without moving the
    # assignment. Both the refusal and the post-state are recorded.
    Select-RoleRow $mainHwnd $unknownId
    Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
    $reservation = Invoke-ReservedRowSelect $mainHwnd $fallbackFemaleVoiceId
    $attemptedAfter = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    $unknownAfter = Get-RoleRowState $mainHwnd $unknownId
    $reservation.ownerVoiceId = $fallbackFemaleVoiceId
    $reservation.attemptedStillUnchecked = -not [bool]$attemptedAfter.checked
    $reservation.assignmentUnchanged = ([string]$unknownAfter.assignment -eq 'en-GB-RyanNeural (edge)')
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'reservation-attempt'; state = $reservation })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-reserved-crossing'

    # The workflow refuses this select attempt, and the follow-up reads prove the
    # assignment and the checkboxes did not move. A role-switch round trip rebuilds
    # the picker rows, so the post-round-trip checkbox states are the honest
    # per-role view; both readings are recorded.
    Select-RoleRow $mainHwnd $narratorId
    Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
    Select-RoleRow $mainHwnd $unknownId
    Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
    $attemptedClean = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    Select-RoleRow $mainHwnd $fallbackFemaleId
    Wait-PickerTitle $mainHwnd 'Edge fallback female' | Out-Null
    $ownerClean = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    $reservation.attemptedUncheckedAfterRoleRoundTrip = -not [bool]$attemptedClean.checked
    $reservation.ownerCheckedAfterRoleRoundTrip = [bool]$ownerClean.checked
    $reservation.attemptedStillDisabled = -not [bool]$attemptedClean.checkboxEnabled
    Add-EvidenceStep -Steps $steps -Step (@{
            step                   = 'reservation-clean-state'
            attemptedUnchecked     = $reservation.attemptedUncheckedAfterRoleRoundTrip
            ownerChecked           = $reservation.ownerCheckedAfterRoleRoundTrip
            attemptedStillDisabled = $reservation.attemptedStillDisabled
        })

    # Character role: set the casting preference, then take an Other-accent voice,
    # which requires broadening the default US+UK filter first.
    Select-RoleRow $mainHwnd $characterId
    $pickerTitle = Wait-PickerTitle $mainHwnd $characterName
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-picker'; title = $pickerTitle })
    Set-RolePreference $mainHwnd $characterId 'Female'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    $preferenceSet = ([string](Get-RoleRowState $mainHwnd $characterId).preference)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-preference'; set = 'Female'; readback = $preferenceSet })

    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $otherOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 3 }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'filter-other-on'; uiVoiceIds = $otherOnIds })
    Invoke-CastingRowSelect $mainHwnd 'en-AU-NatashaNeural'
    $characterAssignment = Wait-RoleAssignment $mainHwnd $characterId 'en-AU-NatashaNeural (edge)'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-assigned'; assignment = $characterAssignment })

    # All roles hold distinct voices against a fresh catalog: the cast is ready.
    $readyFirst = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'first-ready'; readinessText = $readyFirst })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-ready-first'

    # Narrowing the filter hides only unowned off-filter rows: the UK shutdown drops the unowned
    # deprecated Sonia but keeps the UK voice another role holds, and the readiness verdict is
    # untouched. The reserved fallback voice is out of this filter's reach (it is US), so its
    # refusal is proved by the reservation step instead.
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
    $ukOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'en-GB-SoniaNeural') -and @($ids -contains 'en-GB-RyanNeural') -and @($ids -contains 'en-US-AriaNeural') }
    $ryanUkOff = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
    $readinessUkOff = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'filter-uk-off'
            uiVoiceIds         = $ukOffIds
            soniaHidden        = (@($ukOffIds) -notcontains 'en-GB-SoniaNeural')
            ryanKeptVisible    = [bool]$ryanUkOff.present
            readinessUnchanged = ($readinessUkOff -eq 'The cast is ready.')
        })
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
    $ukOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
    $ukOnNatasha = Get-CastingRowState $mainHwnd 'en-AU-NatashaNeural'
    Add-EvidenceStep -Steps $steps -Step (@{
            step                  = 'filter-uk-on'
            uiVoiceIds            = $ukOnIds
            soniaRestored         = (@($ukOnIds) -contains 'en-GB-SoniaNeural')
            ownChoiceStillChecked = [bool]$ukOnNatasha.checked
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-filter-uk-off'

    # Out-of-filter saved choice: switching Other accents off hides the unowned
    # off-filter voices but keeps the character's own choice selected and counted.
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $false
    $otherOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'de-DE-KatjaNeural') -and @($ids -notcontains 'xx-XX-NoGenderNeural') -and @($ids -contains 'en-AU-NatashaNeural') }
    $natashaOtherOff = Get-CastingRowState $mainHwnd 'en-AU-NatashaNeural'
    $characterOtherOff = Get-RoleRowState $mainHwnd $characterId
    $readinessOtherOff = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'filter-other-off'
            uiVoiceIds         = $otherOffIds
            ownChoiceKept      = [bool]$natashaOtherOff.checked
            assignmentRetained = ([string]$characterOtherOff.assignment -eq 'en-AU-NatashaNeural (edge)')
            readinessUnchanged = ($readinessOtherOff -eq 'The cast is ready.')
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-filter-other-off'

    # Outage with a catalog already held: the failed read changes nothing to the held catalog,
    # every assignment stays, and readiness stays complete because readiness is judged by what
    # the catalog lists, never by how recently it was read. The screen names the failed provider
    # in its catalog problem notice and no dialog appears (the refresh wait treats one as a
    # failure); the fixture worker's catalog log is the proof the read happened, and the notice
    # is the screen surface that reports it.
    Set-FixtureMode 'catalog-outage' -StepName 'fixture-mode-set-outage'
    $outageLog = Reset-FixtureCatalogLog
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $outageObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'catalog-outage'
    $catalogProblem = Wait-CastingCatalogProblem $mainHwnd { param($text) $text -match 'edge' }
    $outageAssignments = [ordered]@{
        narrator  = [string](Get-RoleRowState $mainHwnd $narratorId).assignment
        unknown   = [string](Get-RoleRowState $mainHwnd $unknownId).assignment
        character = [string](Get-RoleRowState $mainHwnd $characterId).assignment
    }
    $outageRows = Get-CastingRowIds $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'catalog-outage-held'
            refreshRan     = [bool]$outageObserved.refreshRan
            catalogOutcome = [string]$outageObserved.outcome
            catalogLog     = [string]$outageLog
            catalogLines   = @($outageObserved.requests)
            catalogProblem = [string]$catalogProblem
            readinessText  = (Read-ReadinessText $mainHwnd)
            assignments    = $outageAssignments
            uiVoiceIds     = $outageRows
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-catalog-outage-held'

    # Recovery: catalog-ok again. The read lands, the held catalog is replaced by an identical
    # one, and nothing in the cast moves — same assignments, same readiness, same preference.
    # The log line names the voice count this read actually served.
    Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-restored'
    $restoredLog = Reset-FixtureCatalogLog
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $restoredObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'catalog-ok'
    $catalogProblem = Wait-CastingCatalogProblem $mainHwnd { param($text) [string]::IsNullOrWhiteSpace($text) }
    $restoredAssignments = [ordered]@{
        narrator  = [string](Get-RoleRowState $mainHwnd $narratorId).assignment
        unknown   = [string](Get-RoleRowState $mainHwnd $unknownId).assignment
        character = [string](Get-RoleRowState $mainHwnd $characterId).assignment
    }
    $restoredIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
    $preferenceFinal = ([string](Get-RoleRowState $mainHwnd $characterId).preference)
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'catalog-restored-held'
            refreshRan         = [bool]$restoredObserved.refreshRan
            catalogOutcome     = [string]$restoredObserved.outcome
            catalogLog         = [string]$restoredLog
            catalogLines       = @($restoredObserved.requests)
            catalogProblem     = [string]$catalogProblem
            readinessText      = (Read-ReadinessText $mainHwnd)
            assignments        = $restoredAssignments
            uiVoiceIds         = $restoredIds
            preferenceReadback = $preferenceFinal
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-ready-final'

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md),
    # so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
