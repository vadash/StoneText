<#
.SYNOPSIS
    The automatic-casting phase driver: the click-wait idiom every casting flow repeats
    (Select-RoleRow, Wait-PickerTitle, Invoke-CastingRowSelect, Wait-RoleAssignment,
    Invoke-CastingRandomize, Wait-CastingRoleVector / Wait-RandomizeOffer), grouped by the
    invariant each phase proves so the flows stay a sequence of calls.

.DESCRIPTION
    Each Invoke-Casting* phase takes the flow's state hashtable, drives its UI steps, appends
    its own evidence steps with the field names the verdict reads, and leaves what later
    phases need on the state. No phase computes a verdict boolean; the pure verdict owns
    those. Like the other desktop parts this file closes over the worker session's $driver.
#>

# One Randomize offer, settled on two consecutive identical reads so a mid-refresh sample is
# never recorded as the press's promise.
function Wait-CastingRandomizeOffer {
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
function Get-CastingPromisedCount {
    param([string]$Text)
    if ($Text -match '^Randomize will fill (\d+) roles?\.$') { return [int]$Matches[1] }
    return 0
}

function Get-CastingChangedRoles {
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

# One fixed role taken by hand: select the row, prove the picker retargeted through the
# shared display name, press the voice's select control, and prove the assignment landed.
function Set-CastingStaticVoice {
    param([IntPtr]$MainHwnd, [string]$AppDir, [string]$PhononManifestPath, [string]$RoleId, [string]$RoleTitle, [string]$VoiceId)
    Select-RoleRow $MainHwnd $RoleId
    [void](Wait-PickerTitle $MainHwnd $RoleTitle)
    Invoke-CastingRowSelect $MainHwnd $VoiceId
    if ($VoiceId -in @('en-US-AriaNeural', 'en-GB-RyanNeural')) {
        $gender = if ($VoiceId -eq 'en-GB-RyanNeural') { 'M' } else { 'F' }
        $expected = Get-EdgeAssignmentLabel -VoiceId $VoiceId -Gender $gender
    } else { $expected = Get-PhononAssignmentLabel -AppDir $AppDir -ManifestPath $PhononManifestPath -VoiceId $VoiceId }
    return [string](Wait-RoleAssignment $MainHwnd $RoleId $expected)
}

#
# Invoke-CastingWarmupSettles
#
# The run up to the ready state: import, the real offline BookNLP analysis and its worker
# exit, the settled review rows, the rail across every screen, the character pairing, and
# the fixture-served catalog refresh. Leaves the window, role sets, and review names on
# the state for the casting phases.
function Invoke-CastingWarmupSettles {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $booknlpMarker = $State.BooknlpMarker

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

    $State.Window = $window
    $State.MainHwnd = $mainHwnd
    $State.NarratorId = $narratorId
    $State.UnknownId = $unknownId
    $State.ReviewNames = $reviewNames
    $State.RoleIds = $roleIds
    $State.CharacterIds = $characterIds
    $State.CharacterNames = $characterNames
}

#
# Invoke-CastingAssignStaticsManual
#
# The engine only offers a press once every static role holds a manual voice, so the four
# fixed roles are assigned by hand and the characters are left for Randomize. The Edge
# pair comes from the fixture catalog; the fallback pair comes from the staged Phonon
# catalogue, read the same way the mixed-provider scenario reads it.
function Invoke-CastingAssignStaticsManual {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $narratorId = $State.NarratorId
    $unknownId = $State.UnknownId
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $staticIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)

    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
    $narratorAssignment = [string](Wait-RoleAssignment $mainHwnd $narratorId (Get-EdgeAssignmentLabel -VoiceId 'en-US-AriaNeural' -Gender 'F'))
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; voiceId = 'en-US-AriaNeural'; assignment = $narratorAssignment })
    $unknownAssignment = Set-CastingStaticVoice $mainHwnd $State.AppDir $State.PhononManifestPath $unknownId 'Unknown speaker' 'en-GB-RyanNeural'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; voiceId = 'en-GB-RyanNeural'; assignment = $unknownAssignment })
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $State.AppDir -ManifestPath $State.PhononManifestPath -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $State.AppDir -ManifestPath $State.PhononManifestPath -Gender 'male' -Exclude @($fallbackFemaleVoiceId)
    $fallbackFemaleAssignment = Set-CastingStaticVoice $mainHwnd $State.AppDir $State.PhononManifestPath $fallbackFemaleId 'Fallback female' $fallbackFemaleVoiceId
    $fallbackMaleAssignment = Set-CastingStaticVoice $mainHwnd $State.AppDir $State.PhononManifestPath $fallbackMaleId 'Fallback male' $fallbackMaleVoiceId
    Add-EvidenceStep -Steps $steps -Step (@{
            step             = 'fallback-assigned'
            femaleVoiceId    = $fallbackFemaleVoiceId
            femaleAssignment = $fallbackFemaleAssignment
            maleVoiceId      = $fallbackMaleVoiceId
            maleAssignment   = $fallbackMaleAssignment
            distinctVoices   = ($fallbackFemaleVoiceId -ne $fallbackMaleVoiceId)
        })

    $State.StaticIds = $staticIds
}

#
# Invoke-CastingRandomizeFillsUnassigned
#
# First pass: one press fills the characters, the only roles still holding no manual
# choice. The four statics keep the voices taken by hand.
function Invoke-CastingRandomizeFillsUnassigned {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $characterIds = $State.CharacterIds
    $staticIds = $State.StaticIds

    # count-before: the standing text names how many roles the next press will fill.
    $countBefore = Wait-CastingRandomizeOffer $mainHwnd {
        param($state) $state.countText -match '^Randomize will fill [1-9]\d* roles?\.$' -and [string]::IsNullOrEmpty([string]$state.blockedText)
    }
    $fillCountBefore = Get-CastingPromisedCount ([string]$countBefore.countText)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'count-before'; text = [string]$countBefore.countText; fillCount = $fillCountBefore })

    $countBeforePress = [string](Invoke-CastingRandomize $mainHwnd)
    $firstPass = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $chars = @($roles | Where-Object { $_.roleId -in $characterIds })
            $statics = @($roles | Where-Object { $_.roleId -in $staticIds })
            ($chars.Count -eq $characterIds.Count) -and
            (@($chars | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($chars | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0) -and
            (@($statics | Where-Object { $_.provenance -ne 'yours' }).Count -eq 0)
        })
    $firstOffer = Read-RandomizeState $mainHwnd
    $firstChars = @($firstPass | Where-Object { $_.roleId -in $characterIds })
    $firstStatics = @($firstPass | Where-Object { $_.roleId -in $staticIds })
    $promisedFirst = Get-CastingPromisedCount $countBeforePress
    Add-EvidenceStep -Steps $steps -Step (@{
            step                = 'first-pass'
            countBeforePress    = $countBeforePress
            countAfterPress     = [string]$firstOffer.countText
            blockedText         = [string]$firstOffer.blockedText
            promisedCount       = $promisedFirst
            characterCount      = $firstChars.Count
            charactersAutomatic = (@($firstChars | Where-Object { $_.provenance -eq 'auto' }).Count -eq $firstChars.Count)
            staticsManual       = (@($firstStatics | Where-Object { $_.provenance -eq 'yours' }).Count -eq $firstStatics.Count)
            noBlocked           = [string]::IsNullOrEmpty([string]$firstOffer.blockedText)
            countConsistent     = ($promisedFirst -gt 0) -and ($promisedFirst -eq (@($firstChars | Where-Object { $_.provenance -eq 'auto' }).Count))
            roles               = $firstPass
        })
}

#
# Invoke-CastingBlockedPass
#
# Blocked pass: the Other-only pool holds no Male voice, so the engine must block the male
# character and name all three remedies. The picker keeps every voice another role holds
# visible out of filter, so the narrowed read only requires the whole other pool.
function Invoke-CastingBlockedPass {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $narratorId = $State.NarratorId
    $characterIds = $State.CharacterIds
    $characterNames = $State.CharacterNames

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
    $null = Wait-CastingRandomizeOffer $mainHwnd { param($state) ([string]$state.blockedText).Length -gt 0 }
    $blockedCountBefore = [string](Invoke-CastingRandomize $mainHwnd)
    $blockedState = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $row = @($roles | Where-Object { $_.roleId -eq $blockedRoleId })[0]
            ($null -ne $row) -and ([string]$row.assignment -eq 'not chosen')
        })
    $blockedText = [string](Read-RandomizeState $mainHwnd).blockedText
    # The role row's own problem is the label's HelpText; the vector carries only the assignment.
    $blockedRowState = Get-RoleRowState $mainHwnd $blockedRoleId
    # Meaning, never wording: the offer lists its remedies in its Remedies section, so a reworded
    # remedy still counts. The raw text stays in evidence for debug.
    $remedyMarker = 'Remedies:'
    $remedyAt = $blockedText.IndexOf($remedyMarker)
    $remedySection = if ($remedyAt -ge 0) { $blockedText.Substring($remedyAt + $remedyMarker.Length).Trim() } else { '' }
    $remedyCount = @($remedySection -split '\.' | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }).Count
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
            remedyCount          = $remedyCount
            remediesShown        = ($remedyCount -ge 1)
            rowNotChosen         = ([string]$blockedRowState.assignment -eq 'not chosen')
            rowProblem           = [string]$blockedRowState.problem
            rowHasProblem        = ([string]$blockedRowState.problem).Length -gt 0
            roles                = $blockedState
        })

    $State.BlockedRoleId = $blockedRoleId
}

#
# Invoke-CastingWidePool
#
# Restore: the full accent pool and the preference back to Unrestricted, then a press that
# fills every character automatically while the four manual statics stay put.
function Invoke-CastingWidePool {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $characterIds = $State.CharacterIds
    $staticIds = $State.StaticIds
    $blockedRoleId = $State.BlockedRoleId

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
            $chars = @($roles | Where-Object { $_.roleId -in $characterIds })
            $statics = @($roles | Where-Object { $_.roleId -in $staticIds })
            (@($roles | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($chars | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0) -and
            (@($statics | Where-Object { $_.provenance -ne 'yours' }).Count -eq 0)
        })
    $wideOffer = Read-RandomizeState $mainHwnd
    $wideKey = Get-CastingRoleVectorKey $wideState
    $wideChars = @($wideState | Where-Object { $_.roleId -in $characterIds })
    $wideStatics = @($wideState | Where-Object { $_.roleId -in $staticIds })
    Add-EvidenceStep -Steps $steps -Step (@{
            step                = 'wide-pool'
            uiVoiceIds          = $wideIds
            countBeforePress    = $wideCountBefore
            countAfterPress     = [string]$wideOffer.countText
            blockedText         = [string]$wideOffer.blockedText
            charactersAutomatic = (@($wideChars | Where-Object { $_.provenance -eq 'auto' }).Count -eq $wideChars.Count)
            staticsManual       = (@($wideStatics | Where-Object { $_.provenance -eq 'yours' }).Count -eq $wideStatics.Count)
            noUnassigned        = (@($wideState | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0)
            noBlocked           = [string]::IsNullOrEmpty([string]$wideOffer.blockedText)
            vector              = $wideKey
            roles               = $wideState
        })

    # No takeover: the narrator already holds a voice taken by hand, so there is no automatic
    # holding to take over. The recast presses from the restored wide-pool vector instead.
    $wideAssignments = [ordered]@{}
    foreach ($role in $wideState) { $wideAssignments[[string]$role.roleId] = [string]$role.assignment }
    $State.WideState = $wideState
    $State.WideKey = $wideKey
    $State.WideAssignments = $wideAssignments
}

#
# Invoke-CastingRecastPreservesManual
#
# Recast, first press after the restore: the workflow opens the next round, so the cast
# changes while every static keeps the voice taken by hand. Recast, repeat: reading the
# screen does not advance the round. Then the worker-exit and window-close proofs.
function Invoke-CastingRecastPreservesManual {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $window = $State.Window
    $booknlpMarker = $State.BooknlpMarker
    $characterIds = $State.CharacterIds
    $staticIds = $State.StaticIds
    $wideState = $State.WideState
    $wideKey = $State.WideKey
    $wideAssignments = $State.WideAssignments

    # The sentence read before the press is the snapshot's plan for that round, and the press
    # lands exactly that many fills.
    $recastCountBefore = [string](Invoke-CastingRandomize $mainHwnd)
    $recastFirst = @(Wait-CastingRoleVector $mainHwnd {
            param($roles) (Get-CastingRoleVectorKey $roles) -ne $wideKey
        })
    $recastOffer = Read-RandomizeState $mainHwnd
    $recastKey = Get-CastingRoleVectorKey $recastFirst
    $recastChars = @($recastFirst | Where-Object { $_.roleId -in $characterIds })
    $recastStatics = @($recastFirst | Where-Object { $_.roleId -in $staticIds })
    $promisedRecast = Get-CastingPromisedCount $recastCountBefore
    Add-EvidenceStep -Steps $steps -Step (@{
            step                = 'recast-first'
            countBeforePress    = $recastCountBefore
            countAfterPress     = [string]$recastOffer.countText
            promisedCount       = $promisedRecast
            charactersAutomatic = (@($recastChars | Where-Object { $_.provenance -eq 'auto' }).Count -eq $recastChars.Count)
            staticsKept         = (@($recastStatics | Where-Object { ([string]$_.assignment -eq [string]$wideAssignments[[string]$_.roleId]) -and ([string]$_.provenance -eq 'yours') }).Count -eq $staticIds.Count)
            planReproduced      = ($promisedRecast -gt 0) -and ($promisedRecast -eq (@($recastChars | Where-Object { $_.provenance -eq 'auto' }).Count))
            castChanged         = ($recastKey -ne $wideKey)
            changedRoles        = (Get-CastingChangedRoles $wideState $recastFirst)
            vector              = $recastKey
            roles               = $recastFirst
        })

    # Reading the screen does not advance the round. The pending offer (the snapshot's plan
    # for the next round) reproduces on a second read and the applied cast holds still, so
    # the same round's plan is what a press would apply.
    $settledOffer = Wait-CastingRandomizeOffer $mainHwnd { param($state) $true }
    $countRead1 = [string]$settledOffer.countText
    Wait-UiaSettle -Driver $driver -Milliseconds 700 -Reason 'pending offer reproduction settle'
    $countRead2 = [string](Read-RandomizeState $mainHwnd).countText
    $repeatRoles = Get-CastingRoleVector $mainHwnd
    $vectorRead1 = Get-CastingRoleVectorKey $repeatRoles
    Wait-UiaSettle -Driver $driver -Milliseconds 700 -Reason 'cast reproduction settle'
    $vectorRead2 = Get-CastingRoleVectorKey (Get-CastingRoleVector $mainHwnd)
    $pendingCount = Get-CastingPromisedCount $countRead2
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
