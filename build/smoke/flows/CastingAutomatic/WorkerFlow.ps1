<#
.SYNOPSIS
    CastingAutomatic worker phase: the real offline analysis, the automatic pass, the
    blocked pass with its remedies, narrator takeover, and recast determinism, all
    observed through UI Automation on the scenario's ghost desktop.
#>

function Invoke-CastingAutomaticWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    # Sibling of CastingManual over the same hoisted helpers and fixture catalog:
    # the engine's automatic pass, its blocking surface, narrator takeover of an
    # automatically held voice, and recast determinism.
    function Get-RoleProvenance {
        param([IntPtr]$MainHwnd, [string]$RoleAutoId)
        $row = Find-ElementById $MainHwnd $RoleAutoId
        if ($null -eq $row) { return '' }
        $provCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProvenance')
        $prov = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $provCondition)
        if ($null -eq $prov) { return '' }
        return [string]$prov.Current.Name
    }

    function Read-AutoCastCountText {
        param([IntPtr]$MainHwnd)
        $element = Find-ElementById $MainHwnd 'CastingAutoCastCount'
        if ($null -eq $element) { return '' }
        return [string]$element.Current.Name
    }

    function Read-AutoCastBlockedText {
        param([IntPtr]$MainHwnd)
        $element = Find-ElementById $MainHwnd 'CastingAutoCastBlocked'
        if ($null -eq $element) { return '' }
        return [string]$element.Current.Name
    }

    # Full observable state of every role row plus the two standing TextBlocks.
    function Get-AutoCastState {
        param([IntPtr]$MainHwnd)
        $roles = @()
        foreach ($roleId in (Get-RoleRowIds $MainHwnd)) {
            $state = Get-RoleRowState $MainHwnd $roleId
            $roles += [ordered]@{
                roleId     = $roleId
                assignment = [string]$state.assignment
                problem    = [string]$state.problem
                provenance = (Get-RoleProvenance $MainHwnd $roleId)
            }
        }
        return [ordered]@{
            roles       = $roles
            countText   = (Read-AutoCastCountText $MainHwnd)
            blockedText = (Read-AutoCastBlockedText $MainHwnd)
        }
    }

    # Settles when the full state satisfies the predicate on two consecutive reads,
    # so a transient mid-optimization sample can never be recorded as final.
    function Wait-AutoCastState {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        $last = @{ state = $null }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -RequiredReads 2 `
            -Description 'the automatic casting state to settle into the expected value' `
            -StableKey { param($state) 'automatic-cast' } `
            -Probe {
            $last.state = Get-AutoCastState $MainHwnd
            if ([bool](& $Predicate $last.state)) { $last.state } else { $null }
        } -StateOf {
            param($value)
            if ($null -eq $last.state) { 'no automatic cast state' } else { 'blocked text ' + [string]$last.state.blockedText }
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
        }
    }

    # Stable full-vector key: equal keys mean equal casts.
    function Get-AutoVectorKey {
        param($State)
        return (@($State.roles) | ForEach-Object { '{0}={1}|{2}' -f $_.roleId, $_.assignment, $_.provenance } | Sort-Object) -join "`n"
    }

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-main-empty'
    Import-EpubThroughPicker $window $job.BookStem

    # The real offline BookNLP analysis must finish and the worker exit before any
    # casting step (workerExitedBeforeCasting proof).
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = Wait-WorkerPythonAlive
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

    $automaticReviewState = @{ previousRows = '' }
    $reviewRows = Wait-UiaCondition -Driver $driver -PollMilliseconds 3000 `
        -Description 'the review rows to stabilize after analysis' `
        -Probe {
        $rows = Read-ReviewRowState $mainHwnd
        $joined = (@($rows | ForEach-Object { $_.summary }) -join "`n")
        if ($rows.Count -ge 1 -and $joined -eq $automaticReviewState.previousRows) { return , $rows }
        $automaticReviewState.previousRows = $joined
        return @()
    } -StateOf {
        param($value)
        "last review summaries '$((@($automaticReviewState.previousRows -split "`n") | Where-Object { $_ }) -join ' | ')'"
    }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; names = $reviewNames; summaries = @($reviewRows | ForEach-Object { $_.summary }) })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-review-rows'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; workerGone = (Wait-WorkerPythonGone 90) })

    # The cast roles: narrator + unknown speaker + one row per ranked cluster. The
    # review rows rank in the same order the casting view lists the roles, and the
    # picker title proves each pairing through the shared display name.
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $specialIds = @($narratorId, $unknownId)
    # The screen draws the two reserved fallback rows beside the specials; they are not
    # characters, so the pairing below counts only the ranked character rows.
    $reservedIds = @('CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $nonCharacterIds = @($specialIds + $reservedIds)
    $roleLast = @{ ids = @() }
    $roleIds = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
        -Description 'at least three cast role rows' `
        -Probe {
        $roleLast.ids = Get-RoleRowIds $mainHwnd
        if ($roleLast.ids.Count -ge 3) { return , $roleLast.ids }
        return @()
    } -StateOf {
        param($value)
        "role rows: $(@($roleLast.ids) -join ', ')"
    }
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
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRoleIds = $characterIds; characterNames = $characterNames })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-roles'

    Set-FixtureMode 'catalog-ok' -StepName 'fixture-mode-set-initial'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0 }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'catalog-fresh'; uiVoiceIds = $freshIds; readiness = (Read-ReadinessText $mainHwnd) })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-catalog-fresh'

    # count-before: the standing text names how many roles the pass will fill.
    $countText = [string](Wait-AutoCastState $mainHwnd { param($state) $state.countText -match 'Auto cast will fill (\d+) characters?' }).countText
    if ($countText -notmatch 'Auto cast will fill (\d+) characters?') { throw "auto cast count text unexpected: '$countText'" }
    $fillCount = [int]$Matches[1]
    if ($fillCount -le 0) { throw "auto cast fill count is not positive: '$countText'" }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'count-before'; text = $countText; fillCount = $fillCount })

    # First pass under the current (default US+UK) checkboxes: every character row
    # lands automatic, narrator and unknown speaker stay 'not chosen', no blocks.
    Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
    $firstPass = Wait-AutoCastState $mainHwnd {
        param($state)
        $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
        $specials = @($state.roles | Where-Object { $_.roleId -in $specialIds })
        ($characters.Count -gt 0) -and
        (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
        (@($specials | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 2) -and
        ($state.blockedText -eq '')
    }
    $firstCharacters = @($firstPass.roles | Where-Object { $_.roleId -in $characterIds })
    $firstFilled = @($firstCharacters | Where-Object { $_.provenance -eq 'automatic' }).Count
    $firstPassCountText = [string]$firstPass.countText
    $countConsistent = ($firstPassCountText -match 'Auto cast will fill (\d+) characters?') -and ([int]$Matches[1] -eq $firstFilled) -and ($firstFilled -eq $fillCount)
    Add-EvidenceStep -Steps $steps -Step (@{
            step                    = 'first-pass'
            roles                   = $firstPass.roles
            blockedText             = [string]$firstPass.blockedText
            countText               = $firstPassCountText
            filledCount             = $firstFilled
            everyCharacterAutomatic = ($firstFilled -eq $firstCharacters.Count)
            specialRolesNotChosen   = ((@($firstPass.roles | Where-Object { $_.roleId -in $specialIds -and $_.assignment -eq 'not chosen' }).Count) -eq 2)
            countConsistent         = $countConsistent
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-first-pass'

    # Blocked pass: the Other-only pool holds no Male voice, so the engine must
    # block exactly that character and name all three remedies. The picker keeps
    # every voice another role holds visible out of filter, so the narrowed read
    # expects the whole other pool plus exactly the UK voices the automatic pass
    # already handed to a character.
    $automaticHeldIds = @($firstPass.roles |
            Where-Object { ($_.roleId -in $characterIds) -and ([string]$_.assignment) -notmatch '^not chosen' } |
            ForEach-Object { ([string]$_.assignment) -replace '\s+\([^)]+\)$', '' })
    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $false
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $false
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $otherOnlyIds = Wait-CastingRows $mainHwnd {
        param($ids)
        $otherPool = @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' })
        $offFilterUnheld = @($ids | Where-Object { @('en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural') -contains $_ -and $automaticHeldIds -notcontains $_ })
        ($otherPool.Count -eq 3) -and ($offFilterUnheld.Count -eq 0)
    }
    $blockedRoleId = $characterIds[0]
    Set-RolePreference $mainHwnd $blockedRoleId 'Male'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'blocked preference commit settle'
    Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
    $blockedState = Wait-AutoCastState $mainHwnd { param($state) ([string]$state.blockedText).Length -gt 0 }
    $blockedText = [string]$blockedState.blockedText
    $blockedRow = @($blockedState.roles | Where-Object { $_.roleId -eq $blockedRoleId })[0]
    $remedies = @('Broaden the accent filter.', 'Change the casting preference.', 'Change a manual voice reservation.')
    Add-EvidenceStep -Steps $steps -Step (@{
            step                 = 'blocked-rows'
            uiVoiceIds           = $otherOnlyIds
            preference           = 'Male'
            blockedRoleId        = $blockedRoleId
            blockedCharacterName = $characterNames[0]
            blockedText          = $blockedText
            nonEmpty             = ($blockedText.Length -gt 0)
            namesCharacter       = $blockedText.Contains([string]$characterNames[0])
            remediesComplete     = (@($remedies | Where-Object { $blockedText.Contains($_) }).Count -eq 3)
            rowNotChosen         = ([string]$blockedRow.assignment -eq 'not chosen')
            rowHasProblem        = ([string]$blockedRow.problem).Length -gt 0
            roles                = $blockedState.roles
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-blocked'

    # Restore: the full accent pool, the preference back to Unrestricted, and a
    # clean wide-pool automatic vector to run the takeover from.
    Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $wideIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural', 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 6 }
    Set-RolePreference $mainHwnd $blockedRoleId 'Unrestricted'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'unrestricted preference commit settle'
    Invoke-ButtonById $mainHwnd 'CastingAutoCastButton'
    $wideState = Wait-AutoCastState $mainHwnd {
        param($state)
        $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
        ($characters.Count -gt 0) -and
        (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
        ($state.blockedText -eq '')
    }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'wide-pool'; uiVoiceIds = $wideIds; roles = $wideState.roles; blockedText = [string]$wideState.blockedText })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-wide-pool'

    # Takeover: the narrator takes a voice an automatic character holds. The picker
    # row stays selectable (automatic holdings never reserve), the holder relocates
    # immediately, and every other row keeps its voice.
    $holderRole = @($wideState.roles | Where-Object { $_.roleId -in $characterIds })[0]
    $heldVoice = ([string]$holderRole.assignment) -replace '\s+\([^)]+\)$', ''
    if ($heldVoice -eq [string]$holderRole.assignment) { throw "cannot parse a voice id from assignment '$($holderRole.assignment)'." }
    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    $pickerRow = Get-CastingRowState $mainHwnd $heldVoice
    if ($null -eq $pickerRow) { throw "picker row for '$heldVoice' not reachable for the narrator." }
    Invoke-CastingRowSelect $mainHwnd $heldVoice
    $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId "$heldVoice (edge)"
    $holderAfter = $null
    $holderLast = @{ assignment = [string]$holderRole.assignment }
    $holderAfter = Wait-UiaCondition -Driver $driver -TimeoutSeconds 15 -PollMilliseconds 300 `
        -Description "holder role '$($holderRole.roleId)' to relocate off '$heldVoice'" `
        -Probe {
        $candidate = Get-RoleRowState $mainHwnd $holderRole.roleId
        if ($null -eq $candidate) { return $null }
        $holderLast.assignment = [string]$candidate.assignment
        if ($holderLast.assignment -ne [string]$holderRole.assignment) { return $candidate }
        return $null
    } -StateOf {
        param($value)
        "holder assignment '$($holderLast.assignment)'"
    }
    $afterState = Get-AutoCastState $mainHwnd
    $beforeAssignments = [ordered]@{}
    foreach ($role in $wideState.roles) { $beforeAssignments[[string]$role.roleId] = [string]$role.assignment }
    $afterAssignments = [ordered]@{}
    foreach ($role in $afterState.roles) { $afterAssignments[[string]$role.roleId] = [string]$role.assignment }
    $othersKept = $true
    foreach ($roleId in $beforeAssignments.Keys) {
        if ($roleId -eq $narratorId -or $roleId -eq [string]$holderRole.roleId) { continue }
        if ($afterAssignments[$roleId] -ne $beforeAssignments[$roleId]) { $othersKept = $false }
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step                 = 'takeover'
            voiceId              = $heldVoice
            narratorBefore       = [string]$beforeAssignments[$narratorId]
            narratorAssignment   = $narratorAssignment
            holderRoleId         = [string]$holderRole.roleId
            holderBefore         = [string]$holderRole.assignment
            holderAfter          = [string]$holderAfter.assignment
            holderChanged        = ([string]$holderAfter.assignment -ne [string]$holderRole.assignment)
            holderStillAutomatic = ((Get-RoleProvenance $mainHwnd $holderRole.roleId) -eq 'automatic')
            othersKept           = $othersKept
            pickerRowSelectable  = [bool]$pickerRow.checkboxEnabled
            rolesBefore          = $wideState.roles
            rolesAfter           = $afterState.roles
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-takeover'

    # Recast: manual choices stay fixed, automatics re-optimize, and a repeat is
    # identical (the engine is deterministic; recast never reshuffles).
    Invoke-ButtonById $mainHwnd 'CastingRecastButton'
    $recast1 = Wait-AutoCastState $mainHwnd {
        param($state)
        $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
        $narrator = @($state.roles | Where-Object { $_.roleId -eq $narratorId })[0]
        ([string]$narrator.assignment -eq "$heldVoice (edge)") -and
        (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
        ($state.blockedText -eq '')
    }
    $recast1Vector = Get-AutoVectorKey $recast1
    $recast1Narrator = [string](@($recast1.roles | Where-Object { $_.roleId -eq $narratorId })[0].assignment)
    Add-EvidenceStep -Steps $steps -Step (@{
            step               = 'recast-first'
            narratorAssignment = $recast1Narrator
            manualKept         = ($recast1Narrator -eq "$heldVoice (edge)")
            allAutomatic       = ((@($recast1.roles | Where-Object { $_.roleId -in $characterIds -and $_.provenance -eq 'automatic' }).Count) -eq $characterIds.Count)
            blockedText        = [string]$recast1.blockedText
            vector             = $recast1Vector
            roles              = $recast1.roles
        })
    Invoke-ButtonById $mainHwnd 'CastingRecastButton'
    $recast2 = Wait-AutoCastState $mainHwnd {
        param($state)
        $characters = @($state.roles | Where-Object { $_.roleId -in $characterIds })
        $narrator = @($state.roles | Where-Object { $_.roleId -eq $narratorId })[0]
        ([string]$narrator.assignment -eq "$heldVoice (edge)") -and
        (@($characters | Where-Object { $_.provenance -eq 'automatic' }).Count -eq $characters.Count) -and
        ($state.blockedText -eq '')
    }
    $recast2Vector = Get-AutoVectorKey $recast2
    Add-EvidenceStep -Steps $steps -Step (@{
            step            = 'recast-repeat'
            vector          = $recast2Vector
            repeatIdentical = ($recast1Vector -eq $recast2Vector)
            roles           = $recast2.roles
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'casting-automatic-recast'

    # No orphan worker may survive casting.
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; workerGone = (Wait-WorkerPythonGone 90) })

    # Close through the raw message and verify, with the analysis gate's truth
    # recorded: the UIA WindowPattern layer proved lossy on this ghost desktop
    # (earlier run evidence: Close() returned while the window stayed). A disabled
    # Analyze button at close time would mean the app drains a running analysis
    # and cancels the close; an enabled one means the window must close outright.
    $analyzeReadback = Find-ElementById $mainHwnd 'AnalyzeButton'
    $analyzeEnabledAtClose = ($null -ne $analyzeReadback) -and $analyzeReadback.Current.IsEnabled
    [void][StoneTextSmoke.DialogNative]::PostMessageW($mainHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $appExited = $null -ne (Wait-UiaCondition -Driver $driver -TimeoutSeconds 15 -Optional -PollMilliseconds 400 `
            -Description 'the application process to exit after WM_CLOSE' `
            -Probe { -not (Get-Process -Id $job.ProcessId -ErrorAction SilentlyContinue) } `
            -StateOf { param($value) if ($value) { 'process exited' } else { 'process still running' } })
    $windowClosed = $false
    if (-not $appExited) {
        foreach ($element in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)) {
            $isTarget = ([int]$element.Current.ProcessId -eq [int]$job.ProcessId) -and ([string]$element.Current.Name -eq 'StoneText')
            if ($isTarget) { $windowClosed = $false; break }
            $windowClosed = $true
        }
    }
    $remaining = @()
    if (-not $appExited) {
        foreach ($element in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)) {
            if ([int]$element.Current.ProcessId -eq [int]$job.ProcessId) {
                $remaining += ('name=[{0}] class=[{1}] offscreen={2}' -f
                    $element.Current.Name, $element.Current.ClassName, $element.Current.IsOffscreen)
            }
        }
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step                   = 'window-closed'
            analyzeEnabledAtClose  = $analyzeEnabledAtClose
            windowClosedBeforeExit = $windowClosed
            appExitedWithin15s     = $appExited
            remainingWindows       = $remaining
        })
}
