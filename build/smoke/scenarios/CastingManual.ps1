<#
.SYNOPSIS
    CastingManual: the manual casting screen end to end over a deterministic fixture worker.
#>

New-SmokeScenario -Name 'CastingManual' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') `
    -Description 'Manual casting screen end to end with a deterministic fixture worker (minutes-scale analysis).' `
    -Prepare {
        param($smoke)
        # Fresh app copy per run; the deterministic fixture edge worker is staged OVER
        # the bundle's real worker script because the app hardcodes that path and has
        # no provider override seam. This scenario's catalog is therefore the
        # deterministic fixture, never the live Edge service; the evidence says so.
        $appDir = Join-Path $smoke.SmokeRoot 'casting-app'
        New-Item -ItemType Directory -Force -Path $appDir | Out-Null
        Invoke-BuildRobocopy -Name 'casting app staging' -ArgumentList @(
            $smoke.PublishDir, $appDir,
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
            throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
        }
        $modeFile = Install-FixtureEdgeWorker -AppDir $appDir

        $dataRoot = Join-Path $smoke.SmokeRoot 'casting-data'
        if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        $bookInfo = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
        return @{
            AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
            ModeFile = $modeFile
            LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
        }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $dataRoot = $fixture.DataRoot
        $modeFile = $fixture.ModeFile
        $edgeWorkerDir = Join-Path $appDir 'workers/edge'

        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'casting-manual'
            WorkingDirectory = $fixture.LaunchDir
        })
        try {
            $job = $smoke.InvokeWorker(@{
                Scenario = 'CastingManual'; ProcessId = $app.Pid; TimeoutSeconds = 540
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
                WorkerModeFile = $modeFile
            })
            $exitCode = $smoke.WaitExit($app, 30)

            $freshStep = Get-VerdictStep -Steps $job.steps -Name 'catalog-fresh'
            $rolesStep = Get-VerdictStep -Steps $job.steps -Name 'cast-roles'
            $readyNoCatalogStep = Get-VerdictStep -Steps $job.steps -Name 'readiness-before-catalog'
            $readyBeforeStep = Get-VerdictStep -Steps $job.steps -Name 'readiness-before-analysis'
            $narratorStep = Get-VerdictStep -Steps $job.steps -Name 'narrator-assigned'
            $unknownStep = Get-VerdictStep -Steps $job.steps -Name 'unknown-assigned'
            $characterStep = Get-VerdictStep -Steps $job.steps -Name 'character-assigned'
            $preferenceStep = Get-VerdictStep -Steps $job.steps -Name 'character-preference'
            $reservationStep = Get-VerdictStep -Steps $job.steps -Name 'reservation-attempt'
            $cleanStep = Get-VerdictStep -Steps $job.steps -Name 'reservation-clean-state'
            $otherOnStep = Get-VerdictStep -Steps $job.steps -Name 'filter-other-on'
            $ukOffStep = Get-VerdictStep -Steps $job.steps -Name 'filter-uk-off'
            $ukOnStep = Get-VerdictStep -Steps $job.steps -Name 'filter-uk-on'
            $otherOffStep = Get-VerdictStep -Steps $job.steps -Name 'filter-other-off'
            $firstReadyStep = Get-VerdictStep -Steps $job.steps -Name 'first-ready'
            $outageStep = Get-VerdictStep -Steps $job.steps -Name 'stale-outage'
            $restoredStep = Get-VerdictStep -Steps $job.steps -Name 'restored-ready'
            $mergedStep = Get-VerdictStep -Steps $job.steps -Name 'review-merged'
            $workerGoneStep = Get-VerdictStep -Steps $job.steps -Name 'worker-exited-before-casting'

            $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
            $modeFilePresent = Test-Path $modeFile
            $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

            # Observations only; the pure verdict decides the scenario.
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
            Add-EvidenceStep -Steps $steps -Step @{
                step = 'catalog-staging'; fixtureWorkerPresent = $fixtureWorkerPresent; modeFilePresent = $modeFilePresent
            }
            $reportData = [ordered]@{
                book = $fixture.Book
                appPath = $appDir
                release = [ordered]@{
                    stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
                }
                catalog = [ordered]@{
                    mechanism = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
                    fixtureWorker = 'tests/fixtures/workers/edge_fixture_worker.py'
                    modeControl = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok / catalog-outage)'
                    fixtureWorkerPresent = $fixtureWorkerPresent
                    modeFilePresent = $modeFilePresent
                    sourceRevision = 'fixture-edge-tts 1.0'
                    uiVoiceIdsFresh = $freshStep.uiVoiceIds
                    staleNoticeAfterFresh = [string]$freshStep.staleNotice
                }
                analysis = [ordered]@{
                    reviewRowsAfterAnalysis = [int]$mergedStep.rowsBefore
                    rowsMergedAway = ([int]$mergedStep.rowsBefore - [int]$mergedStep.rowsAfter)
                    survivorRowId = [string]$mergedStep.survivorId
                    workerGone = [bool]$workerGoneStep.workerGone
                }
                roles = [ordered]@{
                    roleRowIds = $rolesStep.roleRowIds
                    characterRowId = [string]$rolesStep.characterRowId
                    characterName = [string]$rolesStep.characterName
                    narratorAssignment = [string]$narratorStep.assignment
                    unknownAssignment = [string]$unknownStep.assignment
                    characterAssignment = [string]$characterStep.assignment
                    readinessBeforeAnalysis = [string]$readyBeforeStep.text
                    readinessBeforeCatalog = [string]$readyNoCatalogStep.text
                }
                preference = [ordered]@{
                    set = [string]$preferenceStep.set
                    readback = [string]$preferenceStep.readback
                }
                reservation = [ordered]@{
                    attemptedVoiceId = [string]$reservationStep.state.voiceId
                    ownerVoiceId = [string]$reservationStep.state.ownerVoiceId
                    checkboxDisabled = [bool]$reservationStep.state.checkboxDisabled
                    toggleThrew = [bool]$reservationStep.state.toggleThrew
                    toggleError = [string]$reservationStep.state.toggleError
                    containerSelectAttempted = [bool]$reservationStep.state.containerSelectAttempted
                    attemptedStillUnchecked = [bool]$reservationStep.state.attemptedStillUnchecked
                    ownerStillChecked = [bool]$reservationStep.state.ownerStillChecked
                    assignmentUnchanged = [bool]$reservationStep.state.assignmentUnchanged
                    ariaUncheckedAfterRoleRoundTrip = [bool]$cleanStep.ariaUnchecked
                    ryanCheckedAfterRoleRoundTrip = [bool]$cleanStep.ryanChecked
                    ariaStillDisabled = [bool]$cleanStep.ariaStillDisabled
                }
                filter = [ordered]@{
                    defaultOffered = $freshStep.uiVoiceIds
                    otherOnVoiceIds = $otherOnStep.uiVoiceIds
                    ukOffVoiceIds = $ukOffStep.uiVoiceIds
                    ukOffHidUnowned = [bool]$ukOffStep.soniaHidden
                    ukOffRyanKeptVisible = [bool]$ukOffStep.ryanKeptVisible
                    ukOffAriaKeptVisible = [bool]$ukOffStep.ariaKeptVisible
                    ukOffRyanUnselectable = [bool]$ukOffStep.ryanUnselectable
                    ukOffAriaUnselectable = [bool]$ukOffStep.ariaUnselectable
                    ukOffReadinessUnchanged = [bool]$ukOffStep.readinessUnchanged
                    ukOnRestored = [bool]$ukOnStep.soniaRestored
                    ukOnOwnChoiceStillChecked = [bool]$ukOnStep.ownChoiceStillChecked
                    otherOffVoiceIds = $otherOffStep.uiVoiceIds
                    otherOffOwnChoiceKept = [bool]$otherOffStep.ownChoiceKept
                    otherOffAssignmentRetained = [bool]$otherOffStep.assignmentRetained
                    otherOffReadinessUnchanged = [bool]$otherOffStep.readinessUnchanged
                }
                readiness = [ordered]@{
                    beforeCatalog = [string]$readyNoCatalogStep.text
                    afterAssignments = [string]$firstReadyStep.readinessText
                }
                outage = [ordered]@{
                    staleNoticeText = [string]$outageStep.staleNotice
                    readinessText = [string]$outageStep.readinessText
                    assignments = $outageStep.assignments
                    reservedStillBlocked = [bool]$outageStep.reservedStillBlocked
                    uiVoiceIds = $outageStep.uiVoiceIds
                }
                restore = [ordered]@{
                    staleNotice = [string]$restoredStep.staleNotice
                    readyText = [string]$restoredStep.readinessText
                    preferenceReadback = [string]$restoredStep.preferenceReadback
                }
                worker = $job
                exitCode = $exitCode
                orphanWorkerPids = @($orphanPids)
            }

            return @{ Steps = $steps; Report = $reportData }
        } finally {
            $smoke.StopApp($app)
            Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    } `
    -WorkerFlow {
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
            if ($names.Count -ge 1 -and $joined -eq $reviewState.previousRows) { return ,$names }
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
            step = 'review-merged'
            rowsBefore = $analysisRows.Count
            rowsAfter = $mergedRows.Count
            survivorId = $(if ($mergedRows.Count -ge 1) { [string]$mergedRows[0].characterId } else { '' })
        })
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone 90) })

        # The cast: narrator + unknown speaker always, the merged survivor as the
        # character role.
        $roleLast = @{ ids = @() }
        $roleIds = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'at least three cast role rows' `
            -Probe {
            $roleLast.ids = Get-RoleRowIds $mainHwnd
            if ($roleLast.ids.Count -ge 3) { return ,$roleLast.ids }
            return @()
        } -StateOf {
            param($value)
            "role rows: $(@($roleLast.ids) -join ', ')"
        }
        $narratorId = 'CastingRoleRow:narrator'
        $unknownId = 'CastingRoleRow:unknown-speaker'
        $characterId = @($roleIds | Where-Object { $_ -ne $narratorId -and $_ -ne $unknownId })[0]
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
        $staleAfterFresh = Read-StaleNotice $mainHwnd
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'catalog-fresh'
            uiVoiceIds = $freshIds
            staleNotice = $staleAfterFresh
            readiness = (Read-ReadinessText $mainHwnd)
        })
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-catalog-fresh'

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

        # Reservation: the narrator's Aria is crossed out and unselectable for the
        # unknown speaker. The strikethrough is the visual rendering; the observable
        # contract is the disabled select control plus the refused selection.
        $reservation = Attempt-SelectReservedRow $mainHwnd 'en-US-AriaNeural'
        $ariaAfter = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
        $ryanAfter = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
        $unknownAfter = Get-RoleRowState $mainHwnd $unknownId
        $reservation.ownerVoiceId = 'en-GB-RyanNeural'
        $reservation.ownerStillChecked = [bool]$ryanAfter.checked
        $reservation.attemptedStillUnchecked = -not [bool]$ariaAfter.checked
        $reservation.assignmentUnchanged = ([string]$unknownAfter.assignment -eq 'en-GB-RyanNeural (edge)')
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'reservation-attempt'; state = $reservation })
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-reserved-crossing'

        # The container-level select moves the ListBox selection even for a pick the
        # workflow refused: the assignment stays with the saved voice while the visual
        # selection rests on the attempted row until the next selection change. A role
        # switch round-trip rebuilds the picker rows, so the post-round-trip checkbox
        # states are the honest per-role view; both readings are recorded.
        Select-RoleRow $mainHwnd $narratorId
        Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
        Select-RoleRow $mainHwnd $unknownId
        Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
        $ariaClean = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
        $ryanClean = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
        $reservation.ariaUncheckedAfterRoleRoundTrip = -not [bool]$ariaClean.checked
        $reservation.ryanCheckedAfterRoleRoundTrip = [bool]$ryanClean.checked
        $reservation.ariaStillDisabled = -not [bool]$ariaClean.checkboxEnabled
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'reservation-clean-state'
            ariaUnchecked = $reservation.ariaUncheckedAfterRoleRoundTrip
            ryanChecked = $reservation.ryanCheckedAfterRoleRoundTrip
            ariaStillDisabled = $reservation.ariaStillDisabled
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

        # Narrowing the filter hides only unowned off-filter rows: the UK shutdown
        # drops the unowned deprecated Sonia but keeps both reserved voices visible
        # (and unselectable — they are reserved for other roles, so they read
        # unchecked and disabled for the active character), and the readiness verdict
        # is untouched.
        Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
        $ukOffIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -notcontains 'en-GB-SoniaNeural') -and @($ids -contains 'en-GB-RyanNeural') -and @($ids -contains 'en-US-AriaNeural') }
        $ryanUkOff = Get-CastingRowState $mainHwnd 'en-GB-RyanNeural'
        $ariaUkOff = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
        $readinessUkOff = Read-ReadinessText $mainHwnd
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'filter-uk-off'
            uiVoiceIds = $ukOffIds
            soniaHidden = (@($ukOffIds) -notcontains 'en-GB-SoniaNeural')
            ryanKeptVisible = [bool]$ryanUkOff.present
            ariaKeptVisible = [bool]$ariaUkOff.present
            ryanUnselectable = -not [bool]$ryanUkOff.checkboxEnabled
            ariaUnselectable = -not [bool]$ariaUkOff.checkboxEnabled
            readinessUnchanged = ($readinessUkOff -eq 'The cast is ready.')
        })
        Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
        $ukOnIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
        $ukOnNatasha = Get-CastingRowState $mainHwnd 'en-AU-NatashaNeural'
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'filter-uk-on'
            uiVoiceIds = $ukOnIds
            soniaRestored = (@($ukOnIds) -contains 'en-GB-SoniaNeural')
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
            step = 'filter-other-off'
            uiVoiceIds = $otherOffIds
            ownChoiceKept = [bool]$natashaOtherOff.checked
            assignmentRetained = ([string]$characterOtherOff.assignment -eq 'en-AU-NatashaNeural (edge)')
            readinessUnchanged = ($readinessOtherOff -eq 'The cast is ready.')
        })
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-filter-other-off'

        # Outage: the fixture dispatches catalog-outage on the next spawn, so the
        # refresh keeps the last catalog stale-marked, blocks readiness, and keeps
        # every choice and reservation visible.
        Set-FixtureMode 'catalog-outage' -StepName 'fixture-mode-set-outage'
        Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
        $outageReady = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
        $outageStale = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'the stale catalog notice after the outage refresh' `
            -Probe {
            $text = Read-StaleNotice $mainHwnd
            if ($text.Length -gt 0) { $text } else { $null }
        } -StateOf {
            param($value)
            "stale notice '$value' (readiness: '$outageReady')"
        }
        $outageAssignments = [ordered]@{
            narrator = [string](Get-RoleRowState $mainHwnd $narratorId).assignment
            unknown = [string](Get-RoleRowState $mainHwnd $unknownId).assignment
            character = [string](Get-RoleRowState $mainHwnd $characterId).assignment
        }
        $outageRows = Get-CastingRowIds $mainHwnd
        $ariaOutage = Get-CastingRowState $mainHwnd 'en-US-AriaNeural'
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'stale-outage'
            staleNotice = $outageStale
            readinessText = $outageReady
            assignments = $outageAssignments
            uiVoiceIds = $outageRows
            reservedStillBlocked = [bool]$ariaOutage.checkboxEnabled -eq $false
        })
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-stale-outage'

        # Recovery: catalog-ok again, the refresh lands fresh, the stale notice
        # clears, and readiness completes to the ready verdict.
        Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-restored'
        Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
        $restoredIds = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-GB-SoniaNeural') }
        Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'the stale catalog notice to clear after the recovery refresh' `
            -Probe {
            (Read-StaleNotice $mainHwnd).Length -eq 0
        } -StateOf {
            param($value)
            "stale notice cleared=$value"
        }
        $restoreStale = Read-StaleNotice $mainHwnd
        $restoredReady = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
        $preferenceFinal = ([string](Get-RoleRowState $mainHwnd $characterId).preference)
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'restored-ready'
            uiVoiceIds = $restoredIds
            staleNotice = $restoreStale
            readinessText = $restoredReady
            preferenceReadback = $preferenceFinal
        })
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-ready-final'

        # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md),
        # so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
        Close-AppWindow $window
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
    } `
    -Verdict 'CastingManual'
