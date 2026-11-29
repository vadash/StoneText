#
# Invoke-CarryOverImportDropsBook
#
# Carry-over import: the committed book arrives through a file drop, the startup catalog read
# settles, and the Carry-over rail entry stays shut until a source is attached. Leaves the
# window on the state for the carry-over phases.
function Invoke-CarryOverImportDropsBook {
    param($State)
    $steps = $State.Steps
    $bookPath = Join-Path $State.Repo 'tests/fixtures/epub/alice-tome1.epub'

    # No screenshots: PrintWindow hands this process's device context to the window's process,
    # which cannot be drawn into, and the ghost desktop's frames are blank by design anyway
    # (docs/agents/smoke.md, Isolation), so the UIA reads below are this scenario's evidence of record.
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

    # The window shows the whole screen it drives: a row that falls below the viewport is clipped
    # out of the automation tree, and the Carry-over report sits under the header, source, and
    # summary lines. Maximizing keeps the desktop's own resolution, so the layout stays honest.
    $null = [StoneTextSmoke.DialogNative]::MaximizeWindow($mainHwnd)
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'maximize layout settle'

    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'ImportButton', 'AnalyzeButton')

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
    Add-EvidenceStep -Steps $steps -Step @{
        step           = 'book-import'
        mechanism      = $dropOutcome
        bookStatus     = $bookStatus
        analyzeEnabled = ($null -ne $analyzeButton -and $analyzeButton.Current.IsEnabled)
        failureText    = (Read-ImportFailureText $mainHwnd)
    }
    # The startup catalog read is what makes this an offline run: the refresh button the
    # settle wait samples stays disabled until the import lands, so the settled read is
    # observed here on the Casting screen, and the analysis below starts from a held
    # catalog rather than a pending read.
    $warmup = Wait-WarmupProgress $mainHwnd -Seconds 180
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'catalog-ready'
            readinessText  = [string]$warmup.readinessText
            catalogProblem = [string]$warmup.catalogProblem
            failureText    = [string]$warmup.failureText
            surface        = 'CastingReadiness'
        })

    # Before a source is attached the Carry-over screen is unreachable: the rail entry is disabled
    # and its line states there is nothing to report from.
    $carryOverRail = Find-ElementById $mainHwnd 'RailCarryOver'
    Add-EvidenceStep -Steps $steps -Step @{
        step             = 'surface-rail'
        carryOverEnabled = ($null -ne $carryOverRail -and $carryOverRail.Current.IsEnabled)
        carryOverStatus  = (Read-ElementName $mainHwnd 'RailCarryOverStatus')
        bookStatus       = (Read-ElementName $mainHwnd 'RailBookStatus')
    }

    $State.Window = $window
    $State.MainHwnd = $mainHwnd
}

#
# Invoke-CarryOverSourceAttachesReport
#
# Source staging: the Carry over cast button opens the real OS picker on <DATA>/books, the
# staged source document is picked there, and the Book screen names it while the rail entry
# opens with the review that analysis has yet to build.
function Invoke-CarryOverSourceAttachesReport {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $sourceFileName = [string]$job.SourceFileName

    # The real user path: the Carry over cast button, then the OS picker it opens on
    # <DATA>/books. UIA root children cannot see the picker (an owned window), so discovery goes
    # through Win32 and interaction through the dialog's own UIA provider. The title is the one
    # MainWindow.PickCarryOverPath gives that picker, and it is what tells the dialog apart from
    # the window itself.
    $dialogTitle = 'Carry over cast'
    Invoke-ButtonById $mainHwnd 'CarryOverButton'
    $dialogHwnd = [IntPtr](Wait-UiaCondition -Driver $driver `
            -Description "the '$dialogTitle' file dialog of process $($job.ProcessId)" `
            -Probe {
            $handle = [StoneTextSmoke.DialogNative]::FileDialogTitledOfPid([uint32]$job.ProcessId, $dialogTitle)
            if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'file dialog not open' } else { 'file dialog open' }
        })
    $itemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $sourceItem = Wait-UiaCondition -Driver $driver -Description "the staged source document in the file dialog" `
        -Probe {
        $liveDialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        $match = $null
        foreach ($candidate in $liveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
            if ($candidate.Current.Name -like 'series-book-1--*') { $match = $candidate; break }
        }
        $match
    } -StateOf {
        param($value)
        if ($null -eq $value) { "no list item named like 'series-book-1--*'" } else { Get-UiaElementState -Element $value }
    }
    Invoke-UiaElement -Element $sourceItem
    $dialogClosed = Wait-UiaCondition -Driver $driver -Description 'the file dialog to close after accepting the source' `
        -Probe { [StoneTextSmoke.DialogNative]::FileDialogTitledOfPid([uint32]$job.ProcessId, $dialogTitle) -eq [IntPtr]::Zero } `
        -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
    Add-EvidenceStep -Steps $steps -Step @{
        step         = 'source-picker'
        dialogOpened = ($dialogHwnd -ne [IntPtr]::Zero)
        itemName     = [string]$sourceItem.Current.Name
        dialogClosed = [bool]$dialogClosed
        failureText  = (Read-ImportFailureText $mainHwnd)
    }

    # The Book screen names the attached file, and the rail entry becomes reachable before
    # analysis creates the pending review.
    $attachedName = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description "the Book line to name '$sourceFileName'" `
        -Probe {
        $name = Read-ElementName $mainHwnd 'CarryOverSourceName'
        if ($name -eq $sourceFileName) { $name } else { $null }
    } -StateOf {
        param($value)
        "source name '$(Read-ElementName $mainHwnd 'CarryOverSourceName')'"
    }
    $carryOverRail = Find-ElementById $mainHwnd 'RailCarryOver'
    $carryOverButton = Find-ElementById $mainHwnd 'CarryOverButton'
    Add-EvidenceStep -Steps $steps -Step @{
        step                   = 'source-attached'
        sourceName             = $attachedName
        railEnabled            = ($null -ne $carryOverRail -and $carryOverRail.Current.IsEnabled)
        railStatus             = (Read-ElementName $mainHwnd 'RailCarryOverStatus')
        carryOverButtonEnabled = ($null -ne $carryOverButton -and $carryOverButton.Current.IsEnabled)
    }
}

#
# Invoke-CarryOverAnalyzeSwitchesReport
#
# The staged fixture analysis runs on Analyze and opens the pending review. The header proves
# the review exists; the following phase proves no candidate is selected or applied yet. The
# process mark is opportunistic, never a gate.
function Invoke-CarryOverAnalyzeSwitchesReport {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd

    # The analysis is the staged fixture worker, and the process mark is the one it was launched
    # with: the app starts workers/booknlp/worker.py, which this app copy replaced. The fixture
    # answers at once and exits, so the mark is an opportunistic observation, never a gate; the
    # switch below is what proves the analysis completed.
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    $analysisWorkers = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 3 -Optional `
            -Description 'the staged analysis worker python process, when it is still alive' -Probe {
            $workers = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    $command = if ($_.CommandLine) { $_.CommandLine.ToLowerInvariant() } else { '' }
                    $command.Contains('booknlp\worker.py')
                })
            if ($workers.Count -eq 0) { return @() }
            return @($workers | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
        } -StateOf {
            param($value)
            "$(@($value).Count) marked analysis workers"
        })
    Add-EvidenceStep -Steps $steps -Step @{
        step          = 'analyze'
        clicked       = $true
        workerRunning = (@($analysisWorkers).Count -gt 0)
        workers       = @($analysisWorkers)
    }

    # Analysis opens the pending report from any screen; assignments stay unchanged until the
    # explicit Apply selected action in the next phase.
    $null = Wait-ElementById $mainHwnd 'CarryOverHeader' -Seconds 120
    Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'carry-over screen swap settle'
    $screenHeaders = [ordered]@{
        ImportButton          = 'Book'
        RenameReviewButton    = 'Review'
        CarryOverHeader       = 'Carry-over'
        CastingHeader         = 'Casting'
        StartConvertingButton = 'Conversion'
    }
    $presentHeaders = @($screenHeaders.Keys | Where-Object { $null -ne (Find-ElementById $mainHwnd $_) })
    Add-EvidenceStep -Steps $steps -Step @{
        step       = 'analysis-switch'
        screen     = $(if ($presentHeaders.Count -eq 1) { [string]$screenHeaders[$presentHeaders[0]] } else { '' })
        markers    = $presentHeaders
        stepLabel  = (Read-StepLabel $mainHwnd)
        sourceLine = (Read-ElementName $mainHwnd 'CarryOverSourceLine')
        summary    = (Read-ElementName $mainHwnd 'CarryOverSummary')
    }
}

#
# Invoke-CarryOverStepLabelsRead
#
# Step-labels sequence: every screen states its own place in the five-step flow, and only the
# active screen renders, so each label is read on the screen the rail just moved to.
function Invoke-CarryOverStepLabelsRead {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd

    $labels = [ordered]@{}
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $labels['book'] = Read-StepLabel $mainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    $labels['review'] = Read-StepLabel $mainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailCarryOver' 'CarryOverHeader'
    $labels['carryOver'] = Read-StepLabel $mainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $labels['casting'] = Read-StepLabel $mainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    $labels['conversion'] = Read-StepLabel $mainHwnd
    Add-EvidenceStep -Steps $steps -Step @{
        step       = 'step-labels'
        book       = $labels['book']
        review     = $labels['review']
        carryOver  = $labels['carryOver']
        casting    = $labels['casting']
        conversion = $labels['conversion']
    }
}

#
# Invoke-CarryOverStaticsFillUnassigned
#
# Randomize fills only unassigned under manual statics: the four static rows are taken by hand,
# the app's own preview timing is recorded beside its target, and one press re-plans characters
# that still hold no assignment.
function Invoke-CarryOverStaticsFillUnassigned {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $manifestPath = $State.PhononManifestPath

    # The casting screen's catalog read, then the four static rows by hand: Randomize is gated on
    # every static role holding a manual voice, so this assignment is the press's precondition.
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $null = Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-US-AriaNeural') }

    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath $manifestPath -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath $manifestPath -Gender 'male'
    # The unknown speaker takes a male Phonon voice the fallback row does not reserve, so the two
    # roles stay distinct while both speak offline.
    $unknownVoiceId = Get-PhononFallbackVoiceId -AppDir $job.AppDir `
        -ManifestPath $manifestPath -Gender 'male' -Exclude @($fallbackMaleVoiceId)
    $narratorLabel = Get-EdgeAssignmentLabel -VoiceId 'en-US-AriaNeural' -Gender 'F'
    $unknownLabel = Get-PhononAssignmentLabel -AppDir $job.AppDir -ManifestPath $manifestPath -VoiceId $unknownVoiceId
    $fallbackFemaleLabel = Get-PhononAssignmentLabel -AppDir $job.AppDir -ManifestPath $manifestPath -VoiceId $fallbackFemaleVoiceId
    $fallbackMaleLabel = Get-PhononAssignmentLabel -AppDir $job.AppDir -ManifestPath $manifestPath -VoiceId $fallbackMaleVoiceId

    Select-RoleRow $mainHwnd $narratorId
    $null = Wait-PickerTitle $mainHwnd 'Narrator'
    Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
    $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId $narratorLabel

    Select-RoleRow $mainHwnd $unknownId
    $null = Wait-PickerTitle $mainHwnd 'Unknown speaker'
    Invoke-CastingRowSelect $mainHwnd $unknownVoiceId
    $unknownAssignment = Wait-RoleAssignment $mainHwnd $unknownId $unknownLabel

    Select-RoleRow $mainHwnd $fallbackFemaleId
    $null = Wait-PickerTitle $mainHwnd 'Fallback female'
    Invoke-CastingRowSelect $mainHwnd $fallbackFemaleVoiceId
    $fallbackFemaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackFemaleId $fallbackFemaleLabel

    Select-RoleRow $mainHwnd $fallbackMaleId
    $null = Wait-PickerTitle $mainHwnd 'Fallback male'
    Invoke-CastingRowSelect $mainHwnd $fallbackMaleVoiceId
    $fallbackMaleAssignment = Wait-RoleAssignment $mainHwnd $fallbackMaleId $fallbackMaleLabel
    Add-EvidenceStep -Steps $steps -Step @{
        step           = 'static-roles'
        narrator       = $narratorAssignment
        unknownSpeaker = $unknownAssignment
        fallbackFemale = $fallbackFemaleAssignment
        fallbackMale   = $fallbackMaleAssignment
    }

    # The measurement: the app timed its own synchronous PreviewRandomize read when the fourth
    # static voice completed the cast. The 50 ms target is judged on the proving machine, so this
    # step records the number and the target beside it, never a bound.
    $previewMilliseconds = Read-PreviewDurationMilliseconds $mainHwnd
    Add-EvidenceStep -Steps $steps -Step @{
        step               = 'preview-duration'
        milliseconds       = $previewMilliseconds
        characters         = [int]$job.CharacterCount
        targetMilliseconds = 50
        countText          = (Read-ElementName $mainHwnd 'CastingAutoCastCount')
        measuredBy         = 'wall time of the workflow''s PreviewRandomize read on the UI thread, measured inside the app when the fourth static voice completed the cast'
    }

    # One press re-plans only characters that hold no assignment after the explicit carry-over
    # application and Drop above.
    $countBefore = Invoke-CastingRandomize $mainHwnd
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'randomize round settle'
    $randomizeState = Read-RandomizeState $mainHwnd
    Add-EvidenceStep -Steps $steps -Step @{
        step        = 'randomize'
        countBefore = $countBefore
        countAfter  = $randomizeState.countText
        blocked     = $randomizeState.blockedText
    }
}

#
# Invoke-CarryOverPendingActions
#
# The pending review starts empty, exposes both populated groups, and writes nothing until
# Apply selected. The flow selects Certain rows, keeps one candidate per offered voice, applies,
# drops one applied voice, then proves rename requires Refresh matches and explicit Reconfirm.
function Invoke-CarryOverPendingActions {
    param($State)
    $job = $State.Job
    $mainHwnd = $State.MainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailCarryOver' 'CarryOverHeader'
    $rowElements = @(Wait-CarryOverRows $mainHwnd -ExpectedRows 5)
    $initialReads = @($rowElements | ForEach-Object { Read-CarryOverRowElement $_ })
    $selectionStates = @($initialReads | ForEach-Object {
            $toggle = Find-ElementById $mainHwnd "CarryOverRowSelect:$([string]$_.roleKey)"
            if ($null -ne $toggle) { Get-UiaToggleState -Element $toggle }
        })
    $certainHeading = Find-ElementById $mainHwnd 'CarryOverCertainHeading'
    $uncertainHeading = Find-ElementById $mainHwnd 'CarryOverUncertainHeading'
    $applyButton = Find-ElementById $mainHwnd 'CarryOverApplySelected'
    $selectButton = Find-ElementById $mainHwnd 'CarryOverSelectCertain'
    $checkButton = Find-ElementById $mainHwnd 'CarryOverCheckUncertain'
    Add-EvidenceStep -Steps $steps -Step @{
        step             = 'review-initial'
        summary          = (Read-ElementName $mainHwnd 'CarryOverSummary')
        renderedCount    = @($rowElements).Count
        selectionStates  = @($selectionStates)
        certainVisible   = ($null -ne $certainHeading -and -not $certainHeading.Current.IsOffscreen)
        uncertainVisible = ($null -ne $uncertainHeading -and -not $uncertainHeading.Current.IsOffscreen)
        selectEnabled    = ($null -ne $selectButton -and $selectButton.Current.IsEnabled)
        applyEnabled     = ($null -ne $applyButton -and $applyButton.Current.IsEnabled)
        states           = @($initialReads | ForEach-Object { [string]$_.state } | Select-Object -Unique)
        checkEnabled   = ($null -ne $checkButton -and $checkButton.Current.IsEnabled)
    }

    # Frank is an Exact display-name match whose Frankie alias also reaches another source row.
    # The row stays Uncertain, but the reader can explicitly select it and see the pending count.
    $exactToggle = Find-ElementById $mainHwnd 'CarryOverRowSelect:4'
    $exactRow = Get-CarryOverRowState $mainHwnd '4'
    if ($null -eq $exactToggle -or $null -eq $exactRow) {
        throw "the exact-name conflicted row offers no selection checkbox."
    }
    $exactSelectable = $exactToggle.Current.IsEnabled
    $exactToggle.SetFocus()
    Send-WindowKey $mainHwnd -Key 'Space'
    $exactSelectedSummary = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'the exact-name conflicted row to select explicitly' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSummary'
        if ($text -like '1 selected *') { $text } else { $null }
    } -StateOf { param($value) "summary '$(Read-ElementName $mainHwnd 'CarryOverSummary')'" }
    $exactToggle = Find-ElementById $mainHwnd 'CarryOverRowSelect:4'
    $exactToggle.SetFocus()
    Send-WindowKey $mainHwnd -Key 'Space'
    $exactResetSummary = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'the exact-name conflicted row to return to unselected' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSummary'
        if ($text -like '0 selected *') { $text } else { $null }
    } -StateOf { param($value) "summary '$(Read-ElementName $mainHwnd 'CarryOverSummary')'" }
    Add-EvidenceStep -Steps $steps -Step @{
        step             = 'review-exact-conflict'
        roleKey          = '4'
        selectable       = $exactSelectable
        match            = [string]$exactRow.match
        ambiguous        = [bool]$exactRow.ambiguous
        selectedSummary  = [string]$exactSelectedSummary
        resetSummary     = [string]$exactResetSummary
    }

    # The staged .env is blank, so the optional action fails before constructing a wire client.
    # Dave is the safe alias-only Uncertain row; its local selection and pending state must survive.
    if ($null -eq $checkButton -or -not $checkButton.Current.IsEnabled) {
        throw "the semantic check button is unavailable beside the safe Uncertain row."
    }
    $uncertainBefore = Get-CarryOverRowState $mainHwnd '2'
    $uncertainToggle = Find-ElementById $mainHwnd 'CarryOverRowSelect:2'
    $summaryBeforeSemantic = Read-ElementName $mainHwnd 'CarryOverSummary'
    $selectionBeforeSemantic = if ($null -eq $uncertainToggle) { '' } else { Get-UiaToggleState -Element $uncertainToggle }
    $envText = if (Test-Path -LiteralPath ([string]$job.LlmEnvFile) -PathType Leaf) {
        Get-Content -LiteralPath ([string]$job.LlmEnvFile) -Raw
    } else { $null }
    Invoke-UiaElement -Element $checkButton
    $semanticFailure = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'the inline semantic failure with no usable .env entry' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSemanticFailure'
        if (-not [string]::IsNullOrWhiteSpace($text)) { $text } else { $null }
    } -StateOf { param($value) "semantic failure '$(Read-ElementName $mainHwnd 'CarryOverSemanticFailure')'" }
    $uncertainAfter = Get-CarryOverRowState $mainHwnd '2'
    $uncertainToggleAfter = Find-ElementById $mainHwnd 'CarryOverRowSelect:2'
    $selectionAfterSemantic = if ($null -eq $uncertainToggleAfter) { '' } else { Get-UiaToggleState -Element $uncertainToggleAfter }
    $summaryAfterSemantic = Read-ElementName $mainHwnd 'CarryOverSummary'
    $failureElement = Find-ElementById $mainHwnd 'CarryOverSemanticFailure'
    Add-EvidenceStep -Steps $steps -Step @{
        step              = 'semantic-unavailable'
        buttonName        = [string]$checkButton.Current.Name
        buttonEnabled     = [bool]$checkButton.Current.IsEnabled
        llmEnvEmpty       = [string]::IsNullOrWhiteSpace($envText)
        roleKey           = '2'
        matchBefore       = [string]$uncertainBefore.match
        stateBefore       = [string]$uncertainBefore.state
        selectionBefore   = $selectionBeforeSemantic
        failureText       = [string]$semanticFailure
        failureVisible    = ($null -ne $failureElement -and -not $failureElement.Current.IsOffscreen)
        matchAfter        = [string]$uncertainAfter.match
        stateAfter        = [string]$uncertainAfter.state
        selectionAfter    = $selectionAfterSemantic
        summaryBefore     = $summaryBeforeSemantic
        summaryAfter      = $summaryAfterSemantic
        localUnchanged    = ($uncertainBefore.state -eq $uncertainAfter.state -and
            $uncertainBefore.match -eq $uncertainAfter.match -and
            $selectionBeforeSemantic -eq $selectionAfterSemantic -and
            $summaryBeforeSemantic -eq $summaryAfterSemantic)
    }


    Invoke-ButtonById $mainHwnd 'CarryOverSelectCertain'
    $selectedSummary = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'Select certain to select the three Certain rows' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSummary'
        if ($text -like '3 selected *') { $text } else { $null }
    } -StateOf { param($value) "summary '$(Read-ElementName $mainHwnd 'CarryOverSummary')'" }

    $readySummary = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'the conflict-free selection to hold three rows' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSummary'
        if ($text -like '3 selected *') { $text } else { $null }
    } -StateOf { param($value) "summary '$(Read-ElementName $mainHwnd 'CarryOverSummary')'" }
    Add-EvidenceStep -Steps $steps -Step @{
        step            = 'review-selected'
        selectedSummary = [string]$selectedSummary
        readySummary    = [string]$readySummary
        applyEnabled    = (Find-ElementById $mainHwnd 'CarryOverApplySelected').Current.IsEnabled
    }

    Invoke-ButtonById $mainHwnd 'CarryOverApplySelected'
    $appliedSummary = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 20 `
        -Description 'Apply selected to clear pending work' `
        -Probe {
        $text = Read-ElementName $mainHwnd 'CarryOverSummary'
        if ($text -like '* not pending') { $text } else { $null }
    } -StateOf { param($value) "summary '$(Read-ElementName $mainHwnd 'CarryOverSummary')'" }
    $currentRows = @((Get-CarryOverRowElements $mainHwnd) | ForEach-Object { $_ })
    $appliedRows = @($currentRows | ForEach-Object { Read-CarryOverRowElement $_ } |
        Where-Object { $_.state -eq 'applied' })
    if ($appliedRows.Count -ne 3) { throw "Apply selected left $($appliedRows.Count) applied rows." }
    Add-EvidenceStep -Steps $steps -Step @{
        step         = 'review-applied'
        summary      = (Read-ElementName $mainHwnd 'CarryOverSummary')
        appliedRoles = @($appliedRows | ForEach-Object { [string]$_.roleKey })
        appliedCount = @($appliedRows).Count
        notPending    = ((Read-ElementName $mainHwnd 'CarryOverSummary') -like '* not pending')
    }

    $bobRow = Wait-CarryOverRowState $mainHwnd '0' 'applied'
    $dropButton = Find-RowDescendantButton (Find-ElementById $mainHwnd 'CarryOverRow:0') 'CarryOverRowDrop'
    if ($null -eq $dropButton) { throw "the applied Bob row offers no Drop button." }
    Invoke-UiaElement -Element $dropButton
    $droppedRow = Wait-CarryOverRowState $mainHwnd '0' 'dropped'
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $assignmentAfterDrop = [string](Get-RoleRowState $mainHwnd 'CastingRoleRow:0').assignment
    Add-EvidenceStep -Steps $steps -Step @{
        step                 = 'row-drop'
        roleKey              = '0'
        stateAfter           = [string]$droppedRow.state
        assignmentAfterDrop  = $assignmentAfterDrop
        summary              = (Read-ElementName $mainHwnd 'CarryOverSummary')
    }

    # Rename the applied Carol row. The accepted voice remains, but its evidence is stale until
    # Refresh matches and explicit Reconfirm; Refresh alone must not silently accept it.
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    $reviewRows = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -ge 2 }
    $renameTarget = @($reviewRows | Where-Object { $_.characterId -eq '1' })[0]
    Set-ReviewRowSelected $mainHwnd $renameTarget.rowId $true
    $null = Wait-EditButtonState $mainHwnd $true $false -Seconds 10
    Set-ReviewRowProposedName $mainHwnd $renameTarget.rowId 'Carrie'
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'RenameReviewButton'
    $renamedRows = Wait-ReviewRows $mainHwnd { param($rows) @($rows | Where-Object { $_.rowId -eq $renameTarget.rowId -and $_.parsed -and $_.parsed.name -eq 'Carrie' }).Count -eq 1 }
    $null = Invoke-RailEntry $mainHwnd 'RailCarryOver' 'CarryOverHeader'
    $staleRow = Wait-CarryOverRowState $mainHwnd '1' 'stale'
    Invoke-ButtonById $mainHwnd 'CarryOverRefreshMatches'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'refresh matches repaint'
    $refreshedRow = Get-CarryOverRowState $mainHwnd '1'
    $reconfirmButton = Find-RowDescendantButton (Find-ElementById $mainHwnd 'CarryOverRow:1') 'CarryOverRowReconfirm'
    Add-EvidenceStep -Steps $steps -Step @{
        step              = 'review-refresh'
        renamedId         = [string]$renameTarget.characterId
        newName           = 'Carrie'
        staleBefore       = [string]$staleRow.state
        staleAfterRefresh = [string]$refreshedRow.state
        reconfirmPresent  = ($null -ne $reconfirmButton)
        summary           = (Read-ElementName $mainHwnd 'CarryOverSummary')
    }
    if ($null -eq $reconfirmButton) { throw "the stale Carol row offers no Reconfirm button." }
    Invoke-UiaElement -Element $reconfirmButton
    $confirmedRow = Wait-CarryOverRowState $mainHwnd '1' 'applied'
    Add-EvidenceStep -Steps $steps -Step @{
        step       = 'row-reconfirm'
        roleKey    = '1'
        stateAfter = [string]$confirmedRow.state
        summary    = (Read-ElementName $mainHwnd 'CarryOverSummary')
    }
}

#
# Invoke-CarryOverImportLocks
#
# An analyzed book still permits source changes while unlocked, while an EPUB drop stages a
# Replace rather than clearing the reviewed book.
function Invoke-CarryOverImportLocks {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $replaceDrop = Send-FileDrop $mainHwnd ([string]$job.ReplacementPath)
    $replaceBarText = Wait-ReplaceBarText $mainHwnd { param($text) -not [string]::IsNullOrWhiteSpace($text) }
    $carryOverButton = Find-ElementById $mainHwnd 'CarryOverButton'
    $importButton = Find-ElementById $mainHwnd 'ImportButton'
    Add-EvidenceStep -Steps $steps -Step @{
        step              = 'import-lock'
        mechanism         = $replaceDrop
        carryOverEnabled  = ($null -ne $carryOverButton -and $carryOverButton.Current.IsEnabled)
        importEnabled     = ($null -ne $importButton -and $importButton.Current.IsEnabled)
        replaceBarPresent = ($null -ne (Find-ElementById $mainHwnd 'ReplaceBarText'))
        replaceBarText    = $replaceBarText
    }
}

# Invoke-CarryOverWindowCloses
#
# Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
# Isolation), so the shared helper posts WM_CLOSE and proves the window gone; the parent's
# exit code is the process proof.
function Invoke-CarryOverWindowCloses {
    param($State)
    Close-AppWindow $State.Window
    Add-EvidenceStep -Steps $State.Steps -Step @{ step = 'window-closed' }
}
