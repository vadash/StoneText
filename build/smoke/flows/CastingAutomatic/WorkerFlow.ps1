<#
.SYNOPSIS
    CastingAutomatic worker phase: the real offline analysis, the engine's automatic pass over the
    fixture Edge catalog, the blocked pass with its remedies, narrator takeover of an automatically
    held voice, and the recast round, all observed through UI Automation on the scenario's ghost
    desktop.
#>

function Invoke-CastingAutomaticWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    # Sibling of CastingManual over the same hoisted helpers and fixture catalog. The ghost
    # desktop's frames are blank by design (docs/agents/smoke.md, Isolation), so the UIA reads
    # below are this scenario's evidence of record and the flow takes no screenshots.

    $booknlpMarker = 'workers\booknlp\worker.py'

    # One Randomize offer, settled on two consecutive identical reads so a mid-refresh sample is
    # never recorded as the press's promise.
    function Wait-RandomizeOffer {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        $last = @{ state = $null }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -RequiredReads 2 `
            -Description 'the Randomize offer to settle into the expected state' `
            -StableKey { param($state) $state.countText + '|' + $state.blockedText } `
            -Probe {
            $last.state = Read-RandomizeState $MainHwnd
            if ([bool](& $Predicate $last.state)) { $last.state } else { $null }
        } -StateOf {
            param($value)
            if ($null -eq $last.state) { 'no Randomize offer' } else { "count '$($last.state.countText)' blocked '$($last.state.blockedText)'" }
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
        }
    }

    # The fill count the standing sentence promises, or 0 when it promises no fill.
    function Get-PromisedCount {
        param([string]$Text)
        if ($Text -match '^Randomize will fill (\d+) roles?\.$') { return [int]$Matches[1] }
        return 0
    }

    function Get-ChangedRoles {
        param($Before, $After)
        $changed = @()
        foreach ($role in @($After)) {
            $prior = @($Before | Where-Object { $_.roleId -eq $role.roleId })[0]
            if ($null -eq $prior -or $prior.assignment -ne $role.assignment -or $prior.provenance -ne $role.provenance) {
                $changed += [string]$role.roleId
            }
        }
        return , $changed
    }

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    Import-EpubThroughPicker $window $job.BookStem

    # The real offline BookNLP analysis must finish and its worker exit before any casting step.
    # The v4 screen warms previews in the background, so both worker waits name the analysis
    # worker: an unnamed wait would see a warm-up worker and report the wrong process.
    Invoke-AppButton $window 'AnalyzeButton' | Out-Null
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = @(Wait-WorkerPythonAlive -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step (@{
            step    = 'worker-python-running'
            marker  = $booknlpMarker
            workers = @($workers)
        })

    # The ranked review rows live on the Review screen; the rail moves there once the analysis has
    # settled, and the rows stabilize on two identical reads.
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    $reviewState = @{ previousRows = '' }
    $reviewRows = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 1000 `
            -Description 'the review rows to stabilize after analysis' `
            -Probe {
            $rows = Read-ReviewRowState $mainHwnd
            $joined = (@($rows | ForEach-Object { $_.summary }) -join "`n")
            if ($rows.Count -ge 1 -and $joined -eq $reviewState.previousRows) { return , $rows }
            $reviewState.previousRows = $joined
            return @()
        } -StateOf {
            param($value)
            "last review summaries '$((@($reviewState.previousRows -split "`n") | Where-Object { $_ }) -join ' | ')'"
        })
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{
            step      = 'review-rows'
            names     = $reviewNames
            summaries = @($reviewRows | ForEach-Object { $_.summary })
        })
    $workerGoneBeforeCasting = [bool](Wait-WorkerPythonGone -Seconds 90 -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step (@{
            step       = 'worker-exited-before-casting'
            marker     = $booknlpMarker
            workerGone = $workerGoneBeforeCasting
        })

    # The rail: every screen is reached through its own entry, and the screen the tree shows is the
    # screen that is active. The status lines and the lock marks are read on the way.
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

    # The cast roles: narrator + unknown speaker + the two reserved fallback rows + one row per
    # ranked cluster. The review rows rank in the same order the casting view lists the roles, and
    # the picker title proves each pairing through the shared display name.
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $nonCharacterIds = @($narratorId, $unknownId, 'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $roleLast = @{ ids = @() }
    $roleIds = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'at least three cast role rows' `
            -Probe {
            $roleLast.ids = Get-RoleRowIds $mainHwnd
            if ($roleLast.ids.Count -ge 3) { return , $roleLast.ids }
            return @()
        } -StateOf {
            param($value)
            "role rows: $(@($roleLast.ids) -join ', ')"
        })
    $characterIds = @($roleIds | Where-Object { $_ -notin $nonCharacterIds })
    if ($characterIds.Count -ne $reviewNames.Count -or @($reviewNames | Where-Object { -not $_ }).Count -gt 0) {
        throw "character role rows ($($characterIds.Count)) do not pair with ranked clusters [$($reviewNames -join '|')]."
    }
    $characterNames = @()
    for ($index = 0; $index -lt $characterIds.Count; $index++) {
        Select-RoleRow $mainHwnd $characterIds[$index]
        [void](Wait-PickerTitle $mainHwnd $reviewNames[$index])
        $characterNames += $reviewNames[$index]
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'cast-roles'
            roleRowIds       = $roleIds
            characterRoleIds = $characterIds
            characterNames   = $characterNames
        })

    # The fixture catalog this scenario stages: the refresh is proven served by the fixture
    # worker's own log, and the picker shows the default US+UK rows.
    Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
    $freshLog = Reset-FixtureCatalogLog
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $freshObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'catalog-ok'
    $freshIds = @(Wait-CastingRows $mainHwnd {
            param($ids)
            @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and
            @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'catalog-fresh'
            uiVoiceIds     = $freshIds
            refreshRan     = [bool]$freshObserved.refreshRan
            catalogOutcome = [string]$freshObserved.outcome
            catalogLog     = [string]$freshLog
            readiness      = (Read-ReadinessText $mainHwnd)
        })

    # count-before: the standing text names how many roles the next press will fill.
    $countBefore = Wait-RandomizeOffer $mainHwnd {
        param($state) $state.countText -match '^Randomize will fill [1-9]\d* roles?\.$' -and [string]::IsNullOrEmpty([string]$state.blockedText)
    }
    $fillCountBefore = Get-PromisedCount ([string]$countBefore.countText)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'count-before'; text = [string]$countBefore.countText; fillCount = $fillCountBefore })

    # First pass: one press plans every speaking role without a manual choice — the narrator, the
    # unknown speaker, and the characters. Provenance is "auto" wherever it lands; the reserved
    # fallback rows join only when a participating provider requires fallback voices (Edge does),
    # so the step records whether they did.
    $countBeforePress = [string](Invoke-CastingRandomize $mainHwnd)
    $firstPass = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $speaking = @($roles | Where-Object { $_.roleId -notlike '*fallback*' })
            ($speaking.Count -ge 3) -and
            (@($speaking | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($speaking | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0)
        })
    $firstOffer = Read-RandomizeState $mainHwnd
    $firstSpeaking = @($firstPass | Where-Object { $_.roleId -notlike '*fallback*' })
    $firstAuto = @($firstPass | Where-Object { $_.provenance -eq 'auto' })
    $firstFallbacks = @($firstPass | Where-Object { $_.roleId -like '*fallback*' })
    $promisedFirst = Get-PromisedCount $countBeforePress
    Add-EvidenceStep -Steps $steps -Step (@{
            step                    = 'first-pass'
            countBeforePress        = $countBeforePress
            countAfterPress         = [string]$firstOffer.countText
            blockedText             = [string]$firstOffer.blockedText
            promisedCount           = $promisedFirst
            filledCount             = $firstAuto.Count
            speakingCount           = $firstSpeaking.Count
            speakingAutomatic       = (@($firstSpeaking | Where-Object { $_.provenance -eq 'auto' }).Count -eq $firstSpeaking.Count)
            narratorAutomatic       = ([string](@($firstPass | Where-Object { $_.roleId -eq $narratorId })[0].provenance) -eq 'auto')
            unknownSpeakerAutomatic = ([string](@($firstPass | Where-Object { $_.roleId -eq $unknownId })[0].provenance) -eq 'auto')
            fallbackCount           = $firstFallbacks.Count
            fallbacksAutomatic      = (@($firstFallbacks | Where-Object { $_.provenance -eq 'auto' }).Count -eq $firstFallbacks.Count)
            countConsistent         = ($promisedFirst -gt 0) -and ($promisedFirst -eq $firstAuto.Count)
            roles                   = $firstPass
        })

    # Blocked pass: the Other-only pool holds no Male voice, so the engine must block the male
    # character and name all three remedies. The picker keeps every voice another role holds
    # visible out of filter, so the narrowed read only requires the whole other pool.
    $otherPoolIds = @('en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural')
    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $false
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $otherOnlyIds = @(Wait-CastingRows $mainHwnd {
            param($ids) @($otherPoolIds | Where-Object { $ids -notcontains $_ }).Count -eq 0
        })
    $blockedRoleId = $characterIds[0]
    Set-RolePreference $mainHwnd $blockedRoleId 'Male'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'blocked preference commit settle'
    $null = Wait-RandomizeOffer $mainHwnd { param($state) ([string]$state.blockedText).Length -gt 0 }
    $blockedCountBefore = [string](Invoke-CastingRandomize $mainHwnd)
    $blockedState = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $row = @($roles | Where-Object { $_.roleId -eq $blockedRoleId })[0]
            ($null -ne $row) -and ([string]$row.assignment -eq 'not chosen')
        })
    $blockedText = [string](Read-RandomizeState $mainHwnd).blockedText
    # The role row's own problem is the label's HelpText; the vector carries only the assignment.
    $blockedRowState = Get-RoleRowState $mainHwnd $blockedRoleId
    $remedies = @('Broaden the accent filter.', 'Change the casting preference.', 'Change a manual voice reservation.')
    Add-EvidenceStep -Steps $steps -Step (@{
            step                 = 'blocked-rows'
            uiVoiceIds           = $otherOnlyIds
            preference           = 'Male'
            blockedRoleId        = $blockedRoleId
            blockedCharacterName = $characterNames[0]
            countBeforePress     = $blockedCountBefore
            blockedText          = $blockedText
            nonEmpty             = ($blockedText.Length -gt 0)
            namesCharacter       = $blockedText.Contains([string]$characterNames[0])
            remediesComplete     = (@($remedies | Where-Object { $blockedText.Contains($_) }).Count -eq 3)
            rowNotChosen         = ([string]$blockedRowState.assignment -eq 'not chosen')
            rowProblem           = [string]$blockedRowState.problem
            rowHasProblem        = ([string]$blockedRowState.problem).Length -gt 0
            roles                = $blockedState
        })

    # Restore: the full accent pool, the preference back to Unrestricted, and a clean wide-pool
    # automatic vector to run the takeover from.
    Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $wideIds = @(Wait-CastingRows $mainHwnd {
            param($ids)
            @($ids | Where-Object {
                    $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural',
                    'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural'
                }).Count -eq 6
        })
    Set-RolePreference $mainHwnd $blockedRoleId 'Unrestricted'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'unrestricted preference commit settle'
    $wideCountBefore = [string](Invoke-CastingRandomize $mainHwnd)
    $wideState = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $speaking = @($roles | Where-Object { $_.roleId -notlike '*fallback*' })
            (@($speaking | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($speaking | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0)
        })
    $wideOffer = Read-RandomizeState $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'wide-pool'
            uiVoiceIds       = $wideIds
            countBeforePress = $wideCountBefore
            countAfterPress  = [string]$wideOffer.countText
            blockedText      = [string]$wideOffer.blockedText
            roles            = $wideState
        })

    # Takeover: the narrator takes a voice an automatic character holds. The picker row stays
    # selectable (automatic holdings never reserve), the holder relocates immediately, and every
    # other row keeps its voice.
    $holderRole = @($wideState | Where-Object { $_.roleId -eq $characterIds[0] })[0]
    $holderBefore = [string]$holderRole.assignment
    $heldVoice = $holderBefore -replace '\s+\([^)]+\)$', ''
    if ($heldVoice -eq $holderBefore) { throw "cannot parse a voice id from assignment '$holderBefore'." }
    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    $pickerRow = Get-CastingRowState $mainHwnd $heldVoice
    if ($null -eq $pickerRow) { throw "picker row for '$heldVoice' not reachable for the narrator." }
    Invoke-CastingRowSelect $mainHwnd $heldVoice
    $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId $holderBefore
    $holderLast = @{ assignment = $holderBefore }
    $null = Wait-UiaCondition -Driver $driver -TimeoutSeconds 15 -PollMilliseconds 300 `
        -Description "holder role '$($holderRole.roleId)' to relocate off '$heldVoice'" `
        -Probe {
        $candidate = Get-RoleRowState $mainHwnd $holderRole.roleId
        if ($null -eq $candidate) { return $null }
        $holderLast.assignment = [string]$candidate.assignment
        if ($holderLast.assignment -ne $holderBefore) { return $candidate }
        return $null
    } -StateOf {
        param($value)
        "holder assignment '$($holderLast.assignment)'"
    }
    $afterState = Get-CastingRoleVector $mainHwnd
    $takeoverKey = Get-CastingRoleVectorKey $afterState
    $beforeAssignments = [ordered]@{}
    foreach ($role in $wideState) { $beforeAssignments[[string]$role.roleId] = [string]$role.assignment }
    $afterAssignments = [ordered]@{}
    foreach ($role in $afterState) { $afterAssignments[[string]$role.roleId] = [string]$role.assignment }
    $othersKept = $true
    foreach ($roleId in $beforeAssignments.Keys) {
        if ($roleId -eq $narratorId -or $roleId -eq [string]$holderRole.roleId) { continue }
        if ($afterAssignments[$roleId] -ne $beforeAssignments[$roleId]) { $othersKept = $false }
    }
    $narratorAfter = @($afterState | Where-Object { $_.roleId -eq $narratorId })[0]
    $holderAfterState = @($afterState | Where-Object { $_.roleId -eq $holderRole.roleId })[0]
    Add-EvidenceStep -Steps $steps -Step (@{
            step                 = 'takeover'
            voiceId              = $heldVoice
            narratorBefore       = [string]$beforeAssignments[$narratorId]
            narratorAssignment   = $narratorAssignment
            narratorProvenance   = [string]$narratorAfter.provenance
            holderRoleId         = [string]$holderRole.roleId
            holderBefore         = $holderBefore
            holderAfter          = [string]$holderAfterState.assignment
            holderChanged        = ([string]$holderAfterState.assignment -ne $holderBefore)
            holderStillAutomatic = ([string]$holderAfterState.provenance -eq 'auto')
            narratorManual       = ([string]$narratorAfter.provenance -eq 'yours')
            othersKept           = $othersKept
            pickerRowSelectable  = [bool]$pickerRow.selectEnabled
            rolesBefore          = $wideState
            rolesAfter           = $afterState
        })

    # Recast, first press after the takeover: the workflow opens the next round, so the cast
    # changes while the narrator keeps the voice taken by hand. The sentence read before the press
    # is the snapshot's plan for that round, and the press lands exactly that many fills.
    $recastCountBefore = [string](Invoke-CastingRandomize $mainHwnd)
    $recastFirst = @(Wait-CastingRoleVector $mainHwnd {
            param($roles) (Get-CastingRoleVectorKey $roles) -ne $takeoverKey
        })
    $recastOffer = Read-RandomizeState $mainHwnd
    $recastKey = Get-CastingRoleVectorKey $recastFirst
    $recastNarrator = @($recastFirst | Where-Object { $_.roleId -eq $narratorId })[0]
    $recastSpeaking = @($recastFirst | Where-Object { $_.roleId -notlike '*fallback*' -and $_.roleId -ne $narratorId })
    $recastAuto = @($recastFirst | Where-Object { $_.provenance -eq 'auto' })
    $promisedRecast = Get-PromisedCount $recastCountBefore
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'recast-first'
            countBeforePress = $recastCountBefore
            countAfterPress  = [string]$recastOffer.countText
            promisedCount    = $promisedRecast
            autoRoles        = $recastAuto.Count
            planReproduced   = ($promisedRecast -gt 0) -and ($promisedRecast -eq $recastAuto.Count)
            castChanged      = ($recastKey -ne $takeoverKey)
            manualKept       = ([string]$recastNarrator.assignment -eq $holderBefore) -and ([string]$recastNarrator.provenance -eq 'yours')
            allAutomatic     = (@($recastSpeaking | Where-Object { $_.provenance -eq 'auto' }).Count -eq $recastSpeaking.Count)
            changedRoles     = (Get-ChangedRoles $afterState $recastFirst)
            vector           = $recastKey
            roles            = $recastFirst
        })

    # Recast, repeat: reading the screen does not advance the round. The pending offer (the
    # snapshot's plan for the next round) reproduces on a second read and the applied cast holds
    # still, so the same round's plan is what a press would apply.
    $settledOffer = Wait-RandomizeOffer $mainHwnd { param($state) $true }
    $countRead1 = [string]$settledOffer.countText
    Wait-UiaSettle -Driver $driver -Milliseconds 700 -Reason 'pending offer reproduction settle'
    $countRead2 = [string](Read-RandomizeState $mainHwnd).countText
    $repeatRoles = Get-CastingRoleVector $mainHwnd
    $vectorRead1 = Get-CastingRoleVectorKey $repeatRoles
    Wait-UiaSettle -Driver $driver -Milliseconds 700 -Reason 'cast reproduction settle'
    $vectorRead2 = Get-CastingRoleVectorKey (Get-CastingRoleVector $mainHwnd)
    $pendingCount = Get-PromisedCount $countRead2
    Add-EvidenceStep -Steps $steps -Step (@{
            step                 = 'recast-repeat'
            countAfterPress      = [string]$recastOffer.countText
            countReads           = @($countRead1, $countRead2)
            countStable          = ($countRead1 -eq $countRead2)
            reproducesAfterPress = ($countRead1 -eq [string]$recastOffer.countText)
            vectorStable         = ($vectorRead1 -eq $vectorRead2)
            castUnchanged        = ($vectorRead2 -eq $recastKey)
            pendingCount         = $pendingCount
            pressAvailable       = [bool](Read-RandomizeState $mainHwnd).enabled
            planReproduces       = ($countRead1 -eq $countRead2) -and ($countRead1 -eq [string]$recastOffer.countText) -and
            ($vectorRead1 -eq $vectorRead2) -and ($vectorRead2 -eq $recastKey)
            roles                = $repeatRoles
        })

    # No analysis worker may survive casting; the background warm-up's workers are a different
    # lifetime and are not this step's subject.
    $workersGone = [bool](Wait-WorkerPythonGone -Seconds 90 -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; marker = $booknlpMarker; workerGone = $workersGone })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
    # Isolation), so the shared helper posts WM_CLOSE and proves the window gone; the parent's
    # exit code is the process proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
