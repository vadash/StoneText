<#
.SYNOPSIS
    The manual-casting phase driver: the hand-assignment idiom, the filter sweeps, and the
    outage/recovery invariants the CastingManual flow calls in order.

.DESCRIPTION
    Each Invoke-CastingManual* phase takes the flow's state hashtable, drives its UI steps,
    appends its own evidence steps with the field names the verdict reads, and leaves what
    later phases need on the state. No phase computes a verdict boolean; the pure verdict
    owns those. Like the other desktop parts this file closes over the worker session's $driver.
#>

#
# Invoke-CastingManualImportSettles
#
# The run up to the ready state: the drop import through the window, the startup read, the
# refused drop during analysis, the merged review rows, the rail across every screen, the
# character pairing, and the fixture-served catalog refresh. Leaves the window, the role
# sets, and the book paths on the state for the casting phases.
function Invoke-CastingManualImportSettles {
    param($State)
    $worker = @{ Job = $State.Job; Steps = $State.Steps; Repo = $State.Repo }
    $job = $worker.Job
    $steps = $worker.Steps
    # The casting-phase UIA helpers (Find-ElementById through Set-FixtureSynthesisMode) stay
    # at harness worker scope, shared with the CastingAutomatic and EdgePreview scenarios.

    # The committed fixture books are the dropped files; the staged copy under the launch folder
    # is the same pinned bytes the parent verified.
    $bookPath = Join-Path $worker.Repo 'tests/fixtures/epub/alice-tome1.epub'
    $replacementPath = Join-Path $worker.Repo 'tests/fixtures/epub/casting-automatic.epub'

    # No screenshots: PrintWindow hands this process's device context to the window's process,
    # which cannot be drawn into, and the ghost desktop's frames are blank by design anyway
    # (docs/agents/smoke.md, Isolation), so the UIA reads below are this scenario's evidence of record.
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'ImportButton', 'AnalyzeButton')

    # The whole window is the drop target: one .epub, no lock, no analysis, nothing importing.
    $dropOutcome = Send-FileDrop $mainHwnd $bookPath
    $bookStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 120 `
        -Description 'the dropped book to import and the Book line to count its chapters' `
        -Probe {
        $status = Read-ElementName $mainHwnd 'RailBookStatus'
        if ($status -match '^\d+ of \d+ chapters included$') { $status } else { $null }
    } -StateOf {
        param($value)
        "book status '$(Read-ElementName $mainHwnd 'RailBookStatus')'"
    }
    $analyzeButton = Find-ElementById $mainHwnd 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'drop-import'
            mechanism      = $dropOutcome
            droppedPath    = $bookPath
            bookStatus     = $bookStatus
            analyzeEnabled = ($null -ne $analyzeButton -and $analyzeButton.Current.IsEnabled)
            failureText    = (Read-ImportFailureText $mainHwnd)
        })
    # The startup catalog read settles once the book is imported: the refresh button the
    # settle wait samples stays disabled until the import lands, so the read is observed
    # here. Readiness, the catalog-problem line, and the failure element are the shipped
    # surfaces that name the settled read.
    $warmup = Wait-WarmupProgress $mainHwnd -Seconds 180
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'warmup'
            readinessText  = [string]$warmup.readinessText
            catalogProblem = [string]$warmup.catalogProblem
            failureText    = [string]$warmup.failureText
            surface        = 'CastingReadiness'
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step      = 'drop-mechanism'
            mechanism = 'WM_DROPFILES: a DROPFILES block allocated inside the app process, delivered to the window with SendMessageTimeout; the window accepts files (DragAcceptFiles), its handler reads the dropped paths, releases only a shell-supplied block (a harness-owned block is marked through the message and released by its sender), and calls the same MainWindowViewModel.DropAsync gate as the OLE OnWindowDrop path'
            rejected  = 'OLE IDropTarget delivery: the window lives on a per-run ghost desktop with no cursor, no activation, and no input-desktop access, so no drag can be started against it and its registered target is not reachable across processes'
        })

    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = Wait-WorkerPythonAlive -Marker 'workers\booknlp\worker.py'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

    # A drop during the analysis is refused by the gate that holds and changes nothing: the
    # refusal line names the analysis, the live book and its in-flight run stay exactly as they were.
    $refusedOutcome = Send-FileDrop $mainHwnd $replacementPath
    $refusalText = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 15 `
        -Description 'the drop refusal to name the analysis gate' -Probe {
        $text = Read-ImportFailureText $mainHwnd
        if ($text -match 'Import refused' -and $text -match 'analysis') { $text } else { $null }
    } -StateOf {
        param($value)
        "failure line '$(Read-ImportFailureText $mainHwnd)'"
    }
    $cancelButton = Find-ElementById $mainHwnd 'CancelAnalysisButton'
    $analyzeDuringRefusal = Find-ElementById $mainHwnd 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step              = 'drop-refused'
            mechanism         = $refusedOutcome
            droppedPath       = $replacementPath
            refusalText       = $refusalText
            analysisRunning   = ($null -ne $cancelButton -and $cancelButton.Current.IsEnabled)
            analyzeStillGated = ($null -ne $analyzeDuringRefusal -and -not $analyzeDuringRefusal.Current.IsEnabled)
            bookStatus        = (Read-ElementName $mainHwnd 'RailBookStatus')
            replaceBarPresent = ($null -ne (Find-ElementById $mainHwnd 'ReplaceBarText'))
        })

    # The review rows live on the Review screen, so the rail moves there once the analysis has
    # settled. Wait for the ranked rows to stabilize (two identical reads), then merge every
    # character row into one so the cast is completable with the fixture's five assignable voices
    # regardless of how many rows the model ranked.
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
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

    $analysisRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-row-state'; count = $analysisRows.Count })
    $mergedRows = $analysisRows
    if ($analysisRows.Count -ge 2) {
        foreach ($row in $analysisRows) { Set-ReviewRowSelected $mainHwnd $row.rowId $true }
        $gates = Wait-EditButtonState $mainHwnd $false $true
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'merge-gates'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })
        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'ConfirmMergeButton'
        $mergedRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -eq 1 }
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step       = 'review-merged'
            rowsBefore = $analysisRows.Count
            rowsAfter  = $mergedRows.Count
            survivorId = $(if ($mergedRows.Count -ge 1) { [string]$mergedRows[0].characterId } else { '' })
        })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone -Seconds 60 -Marker 'workers\booknlp\worker.py') })

    # The rail: every screen is reached through its own entry, and the screen the tree shows is
    # the screen that is active. The status lines and the lock mark are read on the way.
    $railEntries = @(
        (Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'),
        (Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'),
        (Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'),
        (Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader')
    )
    Add-EvidenceStep -Steps $steps -Step (@{
            step    = 'rail'
            entries = $railEntries
            state   = (Read-RailState $mainHwnd)
        })

    # The cast: narrator + unknown speaker always, the two reserved fallback rows, then the
    # merged survivor as the only character role.
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $nonCharacterRoleIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)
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
    # The role row's label text does not surface as a UIA Name; the merged survivor's display name
    # is the same workflow value the picker title shows.
    $characterName = if ($mergedRows.Count -ge 1 -and $mergedRows[0].parsed) { [string]$mergedRows[0].parsed.name } else { '' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRowId = $characterId; characterName = $characterName })

    $readyNoCatalog = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-catalog'; text = $readyNoCatalog })

    Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
    # The startup read already filled this catalog, so the refresh's own served request is what
    # proves this press read again: the log is truncated first and the wait looks for THIS line.
    $freshLog = Reset-FixtureCatalogLog
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $freshObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'catalog-ok'
    $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0 }
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'catalog-fresh'
            uiVoiceIds     = $freshIds
            refreshRan     = [bool]$freshObserved.refreshRan
            catalogOutcome = [string]$freshObserved.outcome
            catalogLog     = [string]$freshLog
            readiness      = (Read-ReadinessText $mainHwnd)
        })

    # The refresh started a new warm-up pass; it runs at low priority while the cast is driven,
    # and a user preview goes ahead of it, so the casts below need no idle cache. The failure
    # element names the refresh outcome; the removed bottom line is never read.
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'warmup-refresh'
            failureText    = (Read-CastingFailureText $mainHwnd)
            surface        = 'CastingFailure'
        })
    $State.Window = $window
    $State.MainHwnd = $mainHwnd
    $State.ReplacementPath = $replacementPath
    $State.NarratorId = $narratorId
    $State.UnknownId = $unknownId
    $State.FallbackFemaleId = $fallbackFemaleId
    $State.FallbackMaleId = $fallbackMaleId
    $State.NonCharacterRoleIds = $nonCharacterRoleIds
    $State.RoleIds = $roleIds
    $State.CharacterId = $characterId
    $State.CharacterName = $characterName
}

#
# Invoke-CastingManualCastTakesVoices
#
# The manual cast: every static role takes its voice by hand, the Randomize rounds fill only
# the characters while the hand choices never move, the keyboard path takes a voice, the
# preview hit/miss/stop sequence plays against the real fixture synthesis, the preference
# commits, the reserved voice stays refused, and the cast reads ready. Leaves the taken
# character voice and the fallback female voice on the state for the filter phases.
function Invoke-CastingManualCastTakesVoices {
    param($State)
    $worker = @{ Job = $State.Job; Repo = $State.Repo }
    $job = $State.Job
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $narratorId = $State.NarratorId
    $unknownId = $State.UnknownId
    $fallbackFemaleId = $State.FallbackFemaleId
    $fallbackMaleId = $State.FallbackMaleId
    $characterId = $State.CharacterId
    $characterName = $State.CharacterName
    # The engine only offers a press once every static role holds a manual voice, so the
    # narrator, the unknown speaker, and both reserved fallback rows take their voices by
    # hand before the first press and Randomize fills only the characters. The fallback pair
    # comes from the staged runtime the app itself reads, so the scenario names no voice id
    # of its own.
    Select-RoleRow $mainHwnd $narratorId
    Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
    Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
    $narratorEdgeLabel = Get-EdgeAssignmentLabel -VoiceId 'en-US-AriaNeural' -Gender 'F'
    $narratorManualAssignment = Wait-RoleAssignment $mainHwnd $narratorId $narratorEdgeLabel
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; voiceId = 'en-US-AriaNeural'; assignment = $narratorManualAssignment })
    Select-RoleRow $mainHwnd $unknownId
    $unknownPickerTitle = Wait-PickerTitle $mainHwnd 'Unknown speaker'
    Invoke-CastingRowSelect $mainHwnd 'en-GB-RyanNeural'
    $unknownEdgeLabel = Get-EdgeAssignmentLabel -VoiceId 'en-GB-RyanNeural' -Gender 'M'
    $unknownAssignment = Wait-RoleAssignment $mainHwnd $unknownId $unknownEdgeLabel
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-picker'; title = $unknownPickerTitle })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; assignment = $unknownAssignment })
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -Gender 'male'
    $fallbackFemaleLabel = Get-PhononAssignmentLabel -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -VoiceId $fallbackFemaleVoiceId
    $fallbackMaleLabel = Get-PhononAssignmentLabel -AppDir $job.AppDir `
        -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json') -VoiceId $fallbackMaleVoiceId
    Select-RoleRow $mainHwnd $fallbackFemaleId
    Wait-PickerTitle $mainHwnd 'Fallback female' | Out-Null
    Invoke-CastingRowSelect $mainHwnd $fallbackFemaleVoiceId
    $fallbackFemaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackFemaleId $fallbackFemaleLabel
    Select-RoleRow $mainHwnd $fallbackMaleId
    Wait-PickerTitle $mainHwnd 'Fallback male' | Out-Null
    Invoke-CastingRowSelect $mainHwnd $fallbackMaleVoiceId
    $fallbackMaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackMaleId $fallbackMaleLabel
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'fallback-assigned'
            femaleVoiceId    = $fallbackFemaleVoiceId
            femaleAssignment = $fallbackFemaleAssignment
            maleVoiceId      = $fallbackMaleVoiceId
            maleAssignment   = $fallbackMaleAssignment
            distinctVoices   = ($fallbackFemaleVoiceId -ne $fallbackMaleVoiceId)
        })

    Invoke-CastingRandomizeProof -MainHwnd $mainHwnd -Steps $steps -NarratorId $narratorId
    $characterVoiceId = Invoke-CastingKeyboardProof -MainHwnd $mainHwnd -Steps $steps -RoleId $characterId -RoleName $characterName

    # Working warm-up fills every admitted preview, so the miss proof below would hit cache.
    # Evicting the finished Edge entries manufactures a genuine miss: the slow synthesis the
    # miss then performs is real, proven by the synth log the proof records. Temporary files
    # stay, so a background write never loses its target mid-flight.
    $previewCacheRoot = Join-Path ([string]$job.DataRoot) 'previews'
    if (Test-Path -LiteralPath $previewCacheRoot -PathType Container) {
        Get-ChildItem -LiteralPath $previewCacheRoot -Recurse -File -Filter '*.mp3' | Remove-Item -Force
    }

    Invoke-CastingPreviewProof -MainHwnd $mainHwnd -Steps $steps

    # The selected-role strip's preference editor commits through the workflow: the chip and the
    # row's spoken name both carry the shown preference and where it came from.
    $characterPickerTitle = Wait-PickerTitle $mainHwnd $characterName
    $chipBefore = [string](Get-RoleRowState $mainHwnd $characterId).preferenceChip
    # Two commits, so the edit is a real change whatever the evidence suggested: the first moves
    # the value away from the current one, the second lands the wanted value as the user's own.
    Set-RolePreference $mainHwnd $characterId 'Unrestricted'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    Set-RolePreference $mainHwnd $characterId 'Female'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    $preferenceState = Get-RoleRowState $mainHwnd $characterId
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'character-preference'
            chipBefore     = $chipBefore
            set            = 'Female'
            readback       = [string]$preferenceState.preference
            preferenceChip = [string]$preferenceState.preferenceChip
            pickerTitle    = $characterPickerTitle
        })

    # Reservation: a fallback row's voice is the one hold the picker refuses. With the unknown
    # speaker active, the female fallback's voice reads struck with its select control disabled,
    # and the row's spoken name states the reservation that refuses it.
    Select-RoleRow $mainHwnd $unknownId
    Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
    $reservation = Invoke-ReservedRowSelect $mainHwnd $fallbackFemaleVoiceId
    $attemptedAfter = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    $unknownAfter = Get-RoleRowState $mainHwnd $unknownId
    $reservation.ownerVoiceId = $fallbackFemaleVoiceId
    $reservation.attemptedStillUnchecked = -not [bool]$attemptedAfter.currentChoice
    $reservation.assignmentUnchanged = ([string]$unknownAfter.assignment -eq $unknownEdgeLabel)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'reservation-attempt'; state = $reservation })

    # A role-switch round trip rebuilds the picker rows, so the post-round-trip state is the honest
    # per-role view; both readings are recorded.
    Select-RoleRow $mainHwnd $narratorId
    Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
    Select-RoleRow $mainHwnd $unknownId
    Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
    $attemptedClean = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    Select-RoleRow $mainHwnd $fallbackFemaleId
    Wait-PickerTitle $mainHwnd 'Fallback female' | Out-Null
    $ownerClean = Get-CastingRowState $mainHwnd $fallbackFemaleVoiceId
    $reservation.attemptedUncheckedAfterRoleRoundTrip = -not [bool]$attemptedClean.currentChoice
    $reservation.ownerCheckedAfterRoleRoundTrip = [bool]$ownerClean.currentChoice
    $reservation.attemptedStillDisabled = -not [bool]$attemptedClean.selectEnabled
    Add-EvidenceStep -Steps $steps -Step (@{
            step                   = 'reservation-clean-state'
            attemptedUnchecked     = $reservation.attemptedUncheckedAfterRoleRoundTrip
            ownerChecked           = $reservation.ownerCheckedAfterRoleRoundTrip
            attemptedStillDisabled = $reservation.attemptedStillDisabled
        })

    # All roles hold distinct voices against a fresh catalog: the cast is ready.
    $readyFirst = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'first-ready'; readinessText = $readyFirst })

    Read-CastingAccessibleProof -MainHwnd $mainHwnd -Steps $steps -NarratorId $narratorId -RoleId $characterId -CharacterVoiceId $characterVoiceId
    $State.CharacterVoiceId = $characterVoiceId
    $State.FallbackFemaleVoiceId = $fallbackFemaleVoiceId
}

#
# Invoke-CastingManualFiltersNarrowTable
#
# The picker offers one fixed table per role, narrowed by the accent selection and the name
# filter only: every off-filter row leaves the offer, while the assignments and the readiness
# verdict stay untouched.
function Invoke-CastingManualFiltersNarrowTable {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $characterId = $State.CharacterId
    $fallbackFemaleId = $State.FallbackFemaleId
    $fallbackFemaleVoiceId = $State.FallbackFemaleVoiceId
    # The picker offers one fixed table per role: the catalog narrowed by the accent selection
    # and the name filter only. Every off-filter row leaves the offer, including a voice another
    # role holds. The assignment and the readiness verdict stay untouched.
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
    $ukOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'en-GB-SoniaNeural') -and @($ids -notcontains 'en-GB-RyanNeural') -and @($ids -contains 'en-US-AriaNeural') }
    $ryanUkOff = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
    $readinessUkOff = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'filter-uk-off'
            uiVoiceIds         = $ukOffIds
            soniaHidden        = (@($ukOffIds) -notcontains 'en-GB-SoniaNeural')
            ryanHidden         = -not [bool]$ryanUkOff.present
            readinessUnchanged = ($readinessUkOff -eq 'The cast is ready.')
        })
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
    $ukOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
    $ukOnAria = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
    Add-EvidenceStep -Steps $steps -Step (@{
            step                  = 'filter-uk-on'
            uiVoiceIds            = $ukOnIds
            soniaRestored         = (@($ukOnIds) -contains 'en-GB-SoniaNeural')
            ownChoiceStillChecked = [bool]$ukOnAria.currentChoice
        })

    # The same fixed table under the Other-accent toggle: Katja leaves the offer with Natasha and
    # the unknown-gender voice even though the character holds Katja, and the role's assignment
    # and the readiness verdict stay untouched.
    $characterAssignmentBeforeOther = [string](Get-RoleRowState $mainHwnd $characterId).assignment
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $false
    $otherOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'xx-XX-NoGenderNeural') -and @($ids -notcontains 'en-AU-NatashaNeural') -and @($ids -notcontains 'de-DE-KatjaNeural') -and @($ids -contains 'en-US-AriaNeural') }
    $katjaOtherOff = Get-CastingRowState $mainHwnd 'de-DE-KatjaNeural'
    $ariaOtherOff = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
    $characterOtherOff = Get-RoleRowState $mainHwnd $characterId
    $readinessOtherOff = Read-ReadinessText $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'filter-other-off'
            uiVoiceIds         = $otherOffIds
            heldRowHidden      = -not [bool]$katjaOtherOff.present
            ownChoiceKept      = [bool]$ariaOtherOff.currentChoice
            assignmentRetained = ([string]$characterOtherOff.assignment -eq $characterAssignmentBeforeOther)
            readinessUnchanged = ($readinessOtherOff -eq 'The cast is ready.')
        })

    # The name filter hides every row it does not match, including the selected role's own current
    # voice, and clears on its own button.
    Select-RoleRow $mainHwnd $fallbackFemaleId
    Wait-PickerTitle $mainHwnd 'Fallback female' | Out-Null
    Set-CastingNameFilter $mainHwnd 'Ryan'
    $nameFilteredIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-RyanNeural') -and @($ids -notcontains $fallbackFemaleVoiceId) }
    $filterBoxText = Read-CastingNameFilter $mainHwnd
    Clear-CastingNameFilter $mainHwnd
    $nameClearedIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-US-AriaNeural') -and @($ids -contains 'en-GB-SoniaNeural') }
    Add-EvidenceStep -Steps $steps -Step (@{
            step            = 'filter-name'
            filterText      = $filterBoxText
            filteredIds     = $nameFilteredIds
            ownChoiceHidden = (@($nameFilteredIds) -notcontains $fallbackFemaleVoiceId)
            clearedIds      = $nameClearedIds
            filterCleared   = ((Read-CastingNameFilter $mainHwnd) -eq '')
        })
}

#
# Invoke-CastingManualOutageKeepsHeldCatalog
#
# Outage with a catalog already held: the failed read changes nothing to the held catalog,
# every assignment stays, and readiness stays complete because readiness is judged by what
# the catalog lists, never by how recently it was read.
function Invoke-CastingManualOutageKeepsHeldCatalog {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $narratorId = $State.NarratorId
    $unknownId = $State.UnknownId
    $characterId = $State.CharacterId
    # Outage with a catalog already held: the failed read changes nothing to the held catalog,
    # every assignment stays, and readiness stays complete because readiness is judged by what
    # the catalog lists, never by how recently it was read. The fixture worker's catalog log is
    # the proof the read happened, and the notice is the screen surface that reports it.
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
}

#
# Invoke-CastingManualRecoveryChangesNothing
#
# Recovery: catalog-ok again. The read lands, the held catalog is replaced by an identical
# one, and nothing in the cast moves — same assignments, same readiness, same preference.
function Invoke-CastingManualRecoveryChangesNothing {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $narratorId = $State.NarratorId
    $unknownId = $State.UnknownId
    $characterId = $State.CharacterId
    # Recovery: catalog-ok again. The read lands, the held catalog is replaced by an identical
    # one, and nothing in the cast moves — same assignments, same readiness, same preference.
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
}

#
# Invoke-CastingManualReplaceResetsWork
#
# The Replace bar stands in front of a book that holds a cast, then the ghost-desktop close:
# WindowPattern.Close() is lossy there, so the shared helper posts WM_CLOSE and proves the
# window gone; the parent's exit code is the process proof.
function Invoke-CastingManualReplaceResetsWork {
    param($State)
    $window = $State.Window
    $mainHwnd = $State.MainHwnd
    $steps = $State.Steps
    $replacementPath = $State.ReplacementPath
    $nonCharacterRoleIds = $State.NonCharacterRoleIds
    Invoke-CastingReplaceProof -Window $window -MainHwnd $mainHwnd -Steps $steps `
        -ReplacementPath $replacementPath -NonCharacterRoleIds $nonCharacterRoleIds

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
    # Isolation), so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
