<#
.SYNOPSIS
    EdgePreview worker phase: the live Edge catalog, the warm-up line, a real drop, the offline
    analysis, the Randomize and manual rounds, a live preview miss/stop/hit, the keyboard path,
    the spoken names, the Replace bar, and the production audio probes, observed through UIA.
#>

function Invoke-EdgePreviewWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    # The one live-service scenario: its catalog, warm-up, miss, and keyboard previews are the
    # real Edge TTS service, and its app copy stages no fixture worker. The analysis is the real
    # bundled BookNLP worker over the tiny dialogue, which supplies a character for the preference.
    $booknlpMarker = 'workers\booknlp\worker.py'
    $edgeMarker = 'workers\edge\worker.py'
    $bookPath = Join-Path $worker.Repo 'tests/fixtures/epub/casting-automatic.epub'
    $replacementPath = Join-Path $worker.Repo 'tests/fixtures/epub/alice-tome1.epub'
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

    # One live preview attempt: playing ends at Stop, a hit shows no Preparing, and a refused
    # request returns Preparing to Play with the screen's own failure sentence. A refusal is
    # neither a hit nor a miss.
    function Wait-EdgePreviewAttempt {
        param([IntPtr]$MainHwnd, [string]$VoiceId, [int]$Seconds = 90)
        $labels = New-Object System.Collections.Generic.List[string]
        $failure = ''
        $deadline = (Get-Date).AddSeconds($Seconds)
        while ((Get-Date) -lt $deadline) {
            $state = Get-CastingRowState $MainHwnd $VoiceId
            $label = if ($null -ne $state) { (([string]$state.playName) -split ' ', 2)[0] } else { '' }
            if ($labels.Count -eq 0 -or $labels[$labels.Count - 1] -ne $label) { $labels.Add($label) }
            if ($label -eq 'Stop') { return [ordered]@{ labels = @($labels); outcome = 'playing'; failure = '' } }
            $failure = Read-ElementName $MainHwnd 'CastingFailure'
            if (($labels -contains 'Preparing') -and $label -eq 'Play' -and $failure.Length -gt 0) {
                return [ordered]@{ labels = @($labels); outcome = 'failed'; failure = $failure }
            }
            Start-Sleep -Milliseconds 120
        }
        return [ordered]@{ labels = @($labels); outcome = 'timeout'; failure = $failure }
    }

    # One Down press inside the picker column: focus must land on a different row.
    function Move-PickerFocus {
        param([IntPtr]$MainHwnd, [string]$Previous)
        Send-WindowKey $MainHwnd -Key 'Down'
        $moved = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 10 -Optional `
            -Description 'the Down key to move keyboard focus to another picker row' -Probe {
            $focus = Get-PickerFocusVoiceId $MainHwnd
            if ($focus -and $focus -ne $Previous) { $focus } else { $null }
        } -StateOf { param($value) "focused picker row '$(Get-PickerFocusVoiceId $MainHwnd)'" }
        if ($null -eq $moved) { throw 'the Down key did not move keyboard focus inside the picker column.' }
        return [string]$moved
    }
    # The warm-up pass starts with the window's automatic startup read: the run pins its scope
    # to the US+UK buckets first (the full catalog would outlast the run) and waits the scoped
    # pass out. The pass owns the accent checkboxes while it runs, so their disabled-then-
    # enabled turn is the settlement signal. The Refresh control cannot serve as the signal
    # because it stays gated on an import the drop below has not made yet, and the readiness
    # line never carries the pass counts.
    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'ImportButton', 'AnalyzeButton')
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    Set-FilterToggle $mainHwnd 'CastingFilterUsAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterUkAccent' $true
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $false
    $warmupSeen = @{ running = $false }
    $warmup = Wait-UiaCondition -Driver $driver -PollMilliseconds 500 -TimeoutSeconds 420 `
        -Description 'the scoped warm-up pass to settle on the Casting screen' -Probe {
        $box = Find-ElementById $mainHwnd 'CastingFilterOtherAccents'
        $enabled = ($null -ne $box -and [bool]$box.Current.IsEnabled)
        $readiness = Read-ReadinessText $mainHwnd
        $problem = Read-CastingCatalogProblem $mainHwnd
        $failure = Read-CastingFailureText $mainHwnd
        if (-not $enabled) { $warmupSeen.running = $true; $null }
        elseif ($warmupSeen.running -and $problem -eq '' -and $failure -eq '') {
            [ordered]@{ readinessText = $readiness; catalogProblem = ''; failureText = '' }
        }
        else { $null }
    } -StateOf {
        param($value)
        "accents enabled=$((Find-ElementById $mainHwnd 'CastingFilterOtherAccents').Current.IsEnabled), problem='$(Read-CastingCatalogProblem $mainHwnd)', failure='$(Read-CastingFailureText $mainHwnd)', sawRunning=$($warmupSeen.running)"
    }
    $accentStates = [ordered]@{ us = ''; uk = ''; other = '' }
    foreach ($entry in @(@{ key = 'us'; id = 'CastingFilterUsAccent' }, @{ key = 'uk'; id = 'CastingFilterUkAccent' }, @{ key = 'other'; id = 'CastingFilterOtherAccents' })) {
        $box = Find-ElementById $mainHwnd $entry.id
        if ($null -ne $box) { $accentStates[$entry.key] = [string](Get-UiaToggleState -Element $box) }
    }
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step           = 'warmup'
            readinessText  = [string]$warmup.readinessText
            catalogProblem = [string]$warmup.catalogProblem
            failureText    = [string]$warmup.failureText
            waitsOutPass   = $true
            surface        = 'CastingReadiness'
            accentScope    = 'US+UK'
            usAccent       = [string]$accentStates.us
            ukAccent       = [string]$accentStates.uk
            otherAccents   = [string]$accentStates.other
        })
    # A drop with nothing in the way is an import: the Book line counts chapters.
    $dropOutcome = Send-FileDrop $mainHwnd $bookPath
    $bookStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 120 `
        -Description 'the dropped book to import and the Book line to count its chapters' `
        -Probe {
        $status = Read-ElementName $mainHwnd 'RailBookStatus'
        if ($status -match '^\d+ of \d+ chapters included$') { $status } else { $null }
    } -StateOf { param($value) "book status '$(Read-ElementName $mainHwnd 'RailBookStatus')'" }
    $analyzeButton = Find-ElementById $mainHwnd 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'drop-import'; mechanism = $dropOutcome; droppedPath = $bookPath; bookStatus = $bookStatus
            analyzeEnabled = ($null -ne $analyzeButton -and $analyzeButton.Current.IsEnabled)
            failureText    = (Read-ImportFailureText $mainHwnd)
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step      = 'drop-mechanism'
            mechanism = 'WM_DROPFILES: a DROPFILES block allocated inside the app process, delivered to the window with SendMessageTimeout; the window accepts files (DragAcceptFiles), its handler reads the dropped paths, and calls the same MainWindowViewModel.DropAsync gate as the OLE OnWindowDrop path'
            rejected  = 'OLE IDropTarget delivery: the window lives on a per-run ghost desktop with no cursor, no activation, and no input-desktop access, so no drag can be started against it'
        })
    Invoke-AppButton $window 'AnalyzeButton' | Out-Null
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = @(Wait-WorkerPythonAlive -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; marker = $booknlpMarker; workers = @($workers) })

    # The ranked review rows stabilize on two identical reads; they name the character roles.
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
            step = 'review-rows'; names = $reviewNames; summaries = @($reviewRows | ForEach-Object { $_.summary })
        })
    $analysisWorkerGone = [bool](Wait-WorkerPythonGone -Seconds 90 -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-exited-before-casting'; marker = $booknlpMarker; workerGone = $analysisWorkerGone })

    # The rail: every screen reached through its own entry, and the screen the tree shows is the
    # screen that is active.
    $railEntries = @(
        (Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'),
        (Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'),
        (Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'),
        (Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader')
    )
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'rail'; entries = $railEntries; state = (Read-RailState $mainHwnd) })

    # A fresh import clears the held catalog with the cast it judged, so the screen's own refresh
    # is the read this recording uses; the startup read is the only other catalog request.
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton' -Seconds 60
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'catalog-refresh-clicked'; surface = 'CastingRefreshButton'
            reason = 'the screen re-reads the live service for this book after the import'
        })
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $nonCharacterRoleIds = @($narratorId, $unknownId, 'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $characterLast = @{ ids = @() }
    $roleIds = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'the cast role rows to include the analyzed characters' `
            -Probe {
            $characterLast.ids = Get-RoleRowIds $mainHwnd
            if (@($characterLast.ids | Where-Object { $_ -notin $nonCharacterRoleIds }).Count -ge 1) { return , $characterLast.ids }
            return @()
        } -StateOf { param($value) "role rows: $(@($characterLast.ids) -join ', ')" })
    $characterIds = @($roleIds | Where-Object { $_ -notin $nonCharacterRoleIds })
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'cast-roles'; roleRowIds = $roleIds
            characterRoleIds = $characterIds; characterNames = $reviewNames
        })

    # The live catalog read: the startup read and the one post-import refresh rendered these rows;
    # the revision comes from the staged runtime's metadata, not a second service request.
    $catalogIds = @(Wait-CastingRows $mainHwnd { param($ids) $ids.Count -gt 0 })
    $revisionSource = @'
import importlib.metadata, json
print(json.dumps({"sourceRevision": "edge-tts %s" % importlib.metadata.version("edge-tts")}))
'@
    $revisionProbe = Invoke-RuntimeProbe -RuntimeDir (Join-Path $job.AppDir 'runtime/edge') `
        -Script $revisionSource -ScriptName 'edge-source-revision'
    $renderDevicePresent = [StoneTextSmoke.AudioMeter]::HasRenderDevice()
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'media-device'; renderDevicePresent = $renderDevicePresent
            probe = 'StoneTextSmoke.AudioMeter.HasRenderDevice (winmm wave-out device count)'
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'catalog-read'; uiRowCount = $catalogIds.Count; uiVoiceIds = @($catalogIds | Select-Object -First 20)
            sourceRevision       = [string]$revisionProbe.sourceRevision
            sourceRevisionSource = 'the staged runtime/edge interpreter''s edge-tts package metadata: the exact string the live worker reports as its catalog source revision'
            catalogProblem = (Read-CastingCatalogProblem $mainHwnd); readiness = (Read-ReadinessText $mainHwnd)
            refreshPressed       = $true
            requests             = 'two app-owned reads: the automatic startup read (cleared by the fresh import) and this one refresh; no worker-protocol probe is sent and the run never loops the service'
            failureText = (Read-CastingFailureText $mainHwnd)
        })

    # The static roles are manual first: the press stays disabled until the narrator, the
    # unknown speaker, and both fallback rows each hold a hand-picked voice. The press itself
    # stays as unasserted setup: the synthesis and spoken-names path below needs an
    # automatically filled cast, and casting itself is proven by the casting flows, so this
    # setup records nothing but the narrator it hands downstream.
    $manual = Select-UnassignedEdgeVoice -MainHwnd $mainHwnd -CatalogIds $catalogIds -Roles @()
    if ($null -eq $manual) { throw 'the live catalog offered no unassigned en-US row for the narrator.' }
    $manualVoiceId = [string]$manual.VoiceId
    Select-RoleRow $mainHwnd $narratorId
    $narratorPickerTitle = Wait-PickerTitle $mainHwnd 'Narrator'
    Invoke-CastingRowSelect $mainHwnd $manualVoiceId
    $narratorAssignment = Wait-RoleAssignmentLike $mainHwnd $narratorId "*Edge-$([string]$manual.DisplayName)"
    foreach ($staticId in @($unknownId, 'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')) {
        Select-RoleRow $mainHwnd $staticId
        $staticRows = @(Wait-CastingRows $mainHwnd { param($ids) $ids.Count -ge 1 })
        $chosen = ''
        foreach ($voiceId in $staticRows) {
            $rowState = Get-CastingRowState $mainHwnd $voiceId
            if ($null -eq $rowState -or -not $rowState.selectEnabled -or $rowState.heldByOther -or $rowState.currentChoice) { continue }
            Invoke-CastingRowSelect $mainHwnd $voiceId
            Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason "manual voice settle for $staticId"
            $chosen = [string]$voiceId
            break
        }
        if ($chosen.Length -eq 0) { throw "no free voice row was selectable for $staticId." }
    }
    $null = Invoke-CastingRandomize $mainHwnd
    $null = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $speaking = @($roles | Where-Object { $_.roleId -notlike '*fallback*' })
            (@($speaking | Where-Object { $_.assignment -ne 'not chosen' }).Count -ge 1) -and
            (@($speaking | Where-Object { $_.provenance -eq 'auto' }).Count -ge 1)
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'narrator-assigned'; pickerTitle = $narratorPickerTitle; roleId = $narratorId
            voiceId = $manualVoiceId; assignment = $narratorAssignment
            entry = 'picker select control on the narrator''s active column'
        })
    # The preference editor is a character's alone; two commits make the edit a real change and
    # land the wanted value as the user's own.
    $characterId = $characterIds[0]
    $chipBefore = [string](Get-RoleRowState $mainHwnd $characterId).preferenceChip
    Set-RolePreference $mainHwnd $characterId 'Unrestricted'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    Set-RolePreference $mainHwnd $characterId 'Female'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    $preferenceState = Get-RoleRowState $mainHwnd $characterId
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'character-preference'; roleId = $characterId; chipBefore = $chipBefore; set = 'Female'
            readback = [string]$preferenceState.preference; preferenceChip = [string]$preferenceState.preferenceChip
        })

    # The spoken names: role rows carry their marks and a character its preference source, picker
    # rows name the holder, and the live region carries the last announcement.
    Select-RoleRow $mainHwnd $narratorId
    $accessiblePickerTitle = Wait-PickerTitle $mainHwnd 'Narrator'
    $roleNames = @()
    foreach ($roleId in (Get-RoleRowIds $mainHwnd)) {
        $state = Get-RoleRowState $mainHwnd $roleId
        if ($null -eq $state) { continue }
        $roleNames += [ordered]@{
            roleId = $roleId; assignment = [string]$state.assignment; provenance = [string]$state.provenance
            preferenceChip = [string]$state.preferenceChip; accessibleName = [string]$state.accessibleName
        }
    }
    # The assignment line no longer names the voice id, so the holder and the current choice
    # are found by their spoken marks instead of derived from the assignment text.
    $holderVoiceId = ''
    $holderRow = $null
    $currentChoiceVoiceId = ''
    $currentChoiceRow = $null
    foreach ($voiceId in $catalogIds) {
        $rowState = Get-CastingRowState $mainHwnd $voiceId
        if ($null -eq $rowState) { continue }
        if ($null -eq $holderRow -and [string]$rowState.accessibleName -match 'held by ') {
            $holderVoiceId = [string]$voiceId; $holderRow = $rowState
        }
        if ($null -eq $currentChoiceRow -and [bool]$rowState.currentChoice) {
            $currentChoiceVoiceId = [string]$voiceId; $currentChoiceRow = $rowState
        }
        if ($null -ne $holderRow -and $null -ne $currentChoiceRow) { break }
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'accessible-names'; pickerTitle = $accessiblePickerTitle; roles = $roleNames; holderRoleId = $characterId
            holderRow        = @{
                voiceId        = $holderVoiceId
                accessibleName = $(if ($null -ne $holderRow) { [string]$holderRow.accessibleName } else { '' })
                selectEnabled  = $(if ($null -ne $holderRow) { [bool]$holderRow.selectEnabled } else { $false })
            }
            currentChoiceRow = @{
                voiceId        = $currentChoiceVoiceId
                accessibleName = $(if ($null -ne $currentChoiceRow) { [string]$currentChoiceRow.accessibleName } else { '' })
                currentChoice  = $(if ($null -ne $currentChoiceRow) { [bool]$currentChoiceRow.currentChoice } else { $false })
            }
            liveRegion = (Read-LiveRegionName $mainHwnd); readiness = (Read-ReadinessText $mainHwnd)
        })

    # Preview, US+UK edge voices only: every audible play in this run stays inside the scoped
    # pool. The scoped pass cached them all, so the run evicts one cached entry to force one
    # genuine live miss; a hit is stopped and the next tried, and a refused request is
    # recorded and skipped.
    $edgePoolIds = @($catalogIds | Where-Object { $_ -match '^en-(US|GB)-' } | Sort-Object)
    if ($edgePoolIds.Count -eq 0) { throw 'the live catalog offered no US/UK edge voice for the preview proof.' }
    $previewCacheRoot = Join-Path $job.DataRoot 'previews/edge'
    $cachedMp3s = @()
    if (Test-Path $previewCacheRoot) { $cachedMp3s = @(Get-ChildItem $previewCacheRoot -Filter *.mp3 -File -ErrorAction SilentlyContinue) }
    if ($cachedMp3s.Count -eq 0) { throw "the scoped pass cached no preview MP3 under $previewCacheRoot." }
    $evicted = Get-Random -InputObject $cachedMp3s
    Remove-Item -LiteralPath $evicted.FullName -Force
    $evictedName = $evicted.Name
    $candidates = $edgePoolIds
    $attempts = @()
    $missVoiceId = ''
    $missLabels = @()
    foreach ($candidate in $candidates) {
        Invoke-CastingRowPlay $mainHwnd $candidate
        $attempt = Wait-EdgePreviewAttempt $mainHwnd $candidate
        $prepared = @($attempt.labels) -contains 'Preparing'
        $attempts += [ordered]@{
            voiceId = $candidate; labels = @($attempt.labels); outcome = [string]$attempt.outcome
            preparing = $prepared; failure = [string]$attempt.failure
        }
        if ([string]$attempt.outcome -eq 'playing') {
            if ($prepared) { $missVoiceId = $candidate; $missLabels = @($attempt.labels); break }
            Invoke-CastingRowPlay $mainHwnd $candidate
            $null = Watch-CastingRowPlay $mainHwnd $candidate {
                param($state) $null -ne $state -and $state.playName -like 'Play *'
            } -TimeoutSeconds 30
        }
    }
    if (-not $missVoiceId) {
        Add-EvidenceStep -Steps $steps -Step (@{
                step = 'preview-miss-attempts'; candidates = @($candidates); attempts = @($attempts)
                evictedFile = $evictedName; evictedCount = 1
            })
        throw "no uncached voice among the US/UK candidates [$($candidates -join ', ')]: every pick was a cache hit or a refused request."
    }
    $liveAfterMiss = Read-LiveRegionName $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'preview-miss'; voiceId = $missVoiceId; labels = @($missLabels); attempts = $attempts
            evictedFile = $evictedName; evictedCount = 1
            preparingObserved = (@($missLabels) -contains 'Preparing'); playingObserved = (@($missLabels) -contains 'Stop')
            firstPickWasHit = ([string]$attempts[0].outcome -eq 'playing' -and -not [bool]$attempts[0].preparing)
            liveRegion = $liveAfterMiss; sentence = 'The quick brown fox jumps over the lazy dog.'
        })
    $labelBeforeStop = Get-CastingRowPlayLabel $mainHwnd $missVoiceId
    if ($labelBeforeStop -ne 'Stop') { throw "the preview was not playing when the stop press was sent (label '$labelBeforeStop')." }
    $liveBeforeStop = Read-LiveRegionName $mainHwnd
    Invoke-CastingRowPlay $mainHwnd $missVoiceId
    $stopLabels = Watch-CastingRowPlay $mainHwnd $missVoiceId {
        param($state) $null -ne $state -and $state.playName -like 'Play *'
    } -TimeoutSeconds 30
    $liveAfterStop = Read-LiveRegionName $mainHwnd
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'preview-stop'; voiceId = $missVoiceId; playingBefore = $labelBeforeStop
            labels = @($stopLabels); stopped = (@($stopLabels) -contains 'Play')
            liveBeforeStop = $liveBeforeStop; liveAfterStop = $liveAfterStop
        })
    Invoke-CastingRowPlay $mainHwnd $missVoiceId
    $hitLabels = Watch-CastingRowPlay $mainHwnd $missVoiceId {
        param($state) $null -ne $state -and $state.playName -like 'Stop *'
    } -TimeoutSeconds 30
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'preview-hit'; voiceId = $missVoiceId; labels = @($hitLabels); cache = 'the miss''s committed entry replayed'
            preparingObserved = (@($hitLabels) -contains 'Preparing'); playingObserved = (@($hitLabels) -contains 'Stop')
        })
    Invoke-CastingRowPlay $mainHwnd $missVoiceId
    $null = Watch-CastingRowPlay $mainHwnd $missVoiceId {
        param($state) $null -ne $state -and $state.playName -like 'Play *'
    } -TimeoutSeconds 30

    # Keyboard: the arrows move inside the column, Space plays/stops the focused row, and Enter
    # takes that voice for the active role. Focus starts on the cached miss voice.
    Select-RoleRow $mainHwnd $narratorId
    $keyboardPickerTitle = Wait-PickerTitle $mainHwnd 'Narrator'
    $focusFirst = Set-CastingRowFocus $mainHwnd $missVoiceId
    $previousFocus = $focusFirst
    $focusedVoiceId = ''
    $assignable = $false
    $focusAttempts = @()
    for ($press = 0; $press -lt 5; $press++) {
        $focusedVoiceId = Move-PickerFocus $mainHwnd $previousFocus
        $previousFocus = $focusedVoiceId
        $focusedState = Get-CastingRowState $mainHwnd $focusedVoiceId
        $assignable = ($null -ne $focusedState -and [bool]$focusedState.selectEnabled)
        $focusAttempts += [ordered]@{ voiceId = $focusedVoiceId; selectEnabled = $assignable }
        if ($assignable) { break }
    }
    if (-not $assignable) { throw "no assignable picker row was reached from '$focusFirst' with Down." }
    # The focused voice's request is live: a refused voice cannot prove Space, so the move and the
    # press repeat until one plays; every press is recorded.
    $spacePlayLabels = @()
    $spaceAttempts = @()
    while ($spaceAttempts.Count -lt 4) {
        Send-WindowKey $mainHwnd -Key 'Space'
        $attempt = Wait-EdgePreviewAttempt $mainHwnd $focusedVoiceId
        $spaceAttempts += [ordered]@{
            voiceId = $focusedVoiceId; labels = @($attempt.labels)
            outcome = [string]$attempt.outcome; failure = [string]$attempt.failure
        }
        if ([string]$attempt.outcome -eq 'playing') { $spacePlayLabels = @($attempt.labels); break }
        $focusedVoiceId = Move-PickerFocus $mainHwnd $previousFocus
        $previousFocus = $focusedVoiceId
        $focusedState = Get-CastingRowState $mainHwnd $focusedVoiceId
        $assignable = ($null -ne $focusedState -and [bool]$focusedState.selectEnabled)
        $focusAttempts += [ordered]@{ voiceId = $focusedVoiceId; selectEnabled = $assignable }
        if (-not $assignable) { throw "the focused row '$focusedVoiceId' cannot be assigned." }
    }
    if ($spacePlayLabels.Count -eq 0) { throw 'no focused picker row played on Space.' }
    $liveAfterSpace = Read-LiveRegionName $mainHwnd
    Send-WindowKey $mainHwnd -Key 'Space'
    $spaceStopLabels = Watch-CastingRowPlay $mainHwnd $focusedVoiceId {
        param($state) $null -ne $state -and $state.playName -like 'Play *'
    } -TimeoutSeconds 30
    Send-WindowKey $mainHwnd -Key 'Enter'
    $keyboardAssignment = Wait-RoleAssignmentLike $mainHwnd $narratorId "*Edge-$(Get-PickerDisplayName $mainHwnd $focusedVoiceId)"
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'keyboard'; activeRole = $narratorId; pickerTitle = $keyboardPickerTitle
            focusedFirst = $focusFirst; focusAttempts = $focusAttempts; focusedAfterDown = $focusedVoiceId
            spaceAttempts = $spaceAttempts; spacePlayLabels = @($spacePlayLabels)
            spaceStopLabels = @($spaceStopLabels); liveRegion = $liveAfterSpace
            assignmentAfterEnter = $keyboardAssignment
        })

    # The Replace bar: with a cast in place, both the Import button and a drop stage the bar
    # instead of clearing the work; it names both books and nothing clears until Replace runs.
    $castVectorBefore = Get-CastingRoleVector $mainHwnd
    $castKeyBefore = Get-CastingRoleVectorKey $castVectorBefore
    # Static roles keep their remembered voices across the import; compare that subset after.
    $staticKeyBeforeReplace = Get-CastingRoleVectorKey @($castVectorBefore | Where-Object { $_.roleId -in $nonCharacterRoleIds })
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    Import-BookThroughPicker $window 'alice-tome1' 'replace'
    $stagedText = Wait-ReplaceBarText $mainHwnd { param($text) $text -match 'Replace ".*" with "alice-tome1\.epub"' }
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $castKeyAfterStaging = Get-CastingRoleVectorKey (Get-CastingRoleVector $mainHwnd)
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'replace-staged'; entry = 'Import button through the OS picker'; barText = $stagedText
            namesLiveBook   = ($stagedText -match 'casting-automatic\.epub')
            namesStagedBook = ($stagedText -match 'alice-tome1\.epub')
            bookStatus = (Read-ElementName $mainHwnd 'RailBookStatus'); reviewStatus = (Read-ElementName $mainHwnd 'RailReviewStatus')
            castUnchanged   = ($castKeyAfterStaging -eq $castKeyBefore)
        })
    Invoke-ButtonById $mainHwnd 'ReplaceDismissButton'
    $barGone = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 10 `
        -Description 'the Replace bar to clear after Not now' -Probe {
        [string]::IsNullOrEmpty((Read-ReplaceBarText $mainHwnd))
    } -StateOf { param($value) "replace bar '$(Read-ReplaceBarText $mainHwnd)'" }
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $castKeyAfterDismiss = Get-CastingRoleVectorKey (Get-CastingRoleVector $mainHwnd)
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'replace-dismissed'; barCleared = [bool]$barGone; barText = (Read-ReplaceBarText $mainHwnd)
            bookStatus = (Read-ElementName $mainHwnd 'RailBookStatus'); reviewStatus = (Read-ElementName $mainHwnd 'RailReviewStatus')
            castUnchanged = ($castKeyAfterDismiss -eq $castKeyBefore)
        })
    $restageOutcome = Send-FileDrop $mainHwnd $replacementPath
    $restagedText = Wait-ReplaceBarText $mainHwnd { param($text) $text -match 'Replace ".*" with "alice-tome1\.epub"' }
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $castKeyAfterDrop = Get-CastingRoleVectorKey (Get-CastingRoleVector $mainHwnd)
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'replace-restaged-by-drop'; mechanism = $restageOutcome; barText = $restagedText
            namesLiveBook   = ($restagedText -match 'casting-automatic\.epub')
            namesStagedBook = ($restagedText -match 'alice-tome1\.epub')
            castUnchanged   = ($castKeyAfterDrop -eq $castKeyBefore)
        })
    # Replace imports the staged book: the bar clears, the analysis and cast reset, and the
    # Analyze gate opens again for the new book.
    Invoke-ButtonById $mainHwnd 'ReplaceButton'
    $replacedStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 120 `
        -Description 'the replaced book to import and the Review screen to hold no characters' `
        -Probe {
        $status = Read-ElementName $mainHwnd 'RailReviewStatus'
        $book = Read-ElementName $mainHwnd 'RailBookStatus'
        if ($status -eq 'No characters' -and [string]::IsNullOrEmpty((Read-ReplaceBarText $mainHwnd)) -and $book -match '^\d+ of \d+ chapters included$') {
            [ordered]@{ bookStatus = $book; reviewStatus = $status }
        } else {
            $null
        }
    } -StateOf {
        param($value)
        "book '$(Read-ElementName $mainHwnd 'RailBookStatus')', review '$(Read-ElementName $mainHwnd 'RailReviewStatus')', bar '$(Read-ReplaceBarText $mainHwnd)'"
    }
    $analyzeAfterReplace = Find-ElementById $mainHwnd 'AnalyzeButton'
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $rolesAfterReplace = Get-RoleRowIds $mainHwnd
    $staticKeyAfterReplace = Get-CastingRoleVectorKey @($rolesAfterReplace | Where-Object { $_ -in $nonCharacterRoleIds } | ForEach-Object {
            $state = Get-RoleRowState $mainHwnd $_
            [ordered]@{ roleId = $_; assignment = [string]$state.assignment; provenance = [string]$state.provenance }
        })
    Add-EvidenceStep -Steps $steps -Step @{
            step = 'replace-accepted'; entry = 'Replace button'; barCleared = [string]::IsNullOrEmpty((Read-ReplaceBarText $mainHwnd))
            bookStatus = [string]$replacedStatus.bookStatus; reviewStatus = [string]$replacedStatus.reviewStatus
            analyzeEnabled    = ($null -ne $analyzeAfterReplace -and $analyzeAfterReplace.Current.IsEnabled)
            readiness = (Read-ReadinessText $mainHwnd); roleRowIds = $rolesAfterReplace
            characterRowsGone = (@($rolesAfterReplace | Where-Object { $_ -notin $nonCharacterRoleIds }).Count -eq 0)
            castReset         = ($staticKeyAfterReplace -eq $staticKeyBeforeReplace)
        }

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
    # Isolation), so the helper posts WM_CLOSE; the parent's exit code is the process proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
    # The one-shot edge worker: after the window closed its pass is cancelled, so this is the
    # no-orphan proof for that worker.
    $edgeWorkersGone = [bool](Wait-WorkerPythonGone -Seconds 60 -Marker $edgeMarker)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; marker = $edgeMarker; workerGone = $edgeWorkersGone })

    # The live MP3 the miss committed, measured by the production frame walk through the staged
    # runtime; the profile is EdgeNativeAudioContractTests' contract, so this records no policy.
    $previewRoot = Join-Path $job.DataRoot 'previews/edge'
    $mp3 = $null
    if (Test-Path $previewRoot) {
        $mp3 = @(Get-ChildItem $previewRoot -Filter *.mp3 -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTimeUtc -Descending) | Select-Object -First 1
    }
    if ($null -eq $mp3) { throw "no committed preview MP3 under $previewRoot." }
    $formatProbeSource = @'
import json, os, sys
sys.path.insert(0, os.environ["SMOKE_WORKER_DIR"])
import worker
path = os.environ["SMOKE_MP3"]
frames, duration = worker.measure_mp3(path)
size = os.path.getsize(path)
print(json.dumps({"bytes": size, "frames": frames, "durationSeconds": round(duration, 3),
                  "arithmeticBitrateBps": int(size * 8 / duration) if duration > 0 else 0}))
'@
    $formatProbe = Invoke-RuntimeProbe -RuntimeDir (Join-Path $job.AppDir 'runtime/edge') `
        -Script $formatProbeSource -ScriptName 'edge-format' `
        -Environment @{ SMOKE_WORKER_DIR = (Join-Path $job.AppDir 'workers/edge'); SMOKE_MP3 = $mp3.FullName }
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'format-probe'; file = $mp3.Name; bytes = [long]$formatProbe.bytes; frames = [int]$formatProbe.frames
            method    = 'MP3 frame walk (worker.measure_mp3) through the staged runtime/edge interpreter; bitrate from exact size/duration arithmetic'
            selection = 'newest committed MP3 in the live preview cache of this run'
            durationSeconds = [double]$formatProbe.durationSeconds; arithmeticBitrateBps = [int]$formatProbe.arithmeticBitrateBps
        })

    # The production preview player hosted headlessly: the published StoneText.App player decodes
    # the committed WAV fixture through the bundled FFmpeg and writes it to the wave-out device.
    $previewFixture = Join-Path $worker.Repo 'tests/fixtures/audio/preview-fixture.wav'
    if (-not (Test-Path $previewFixture)) { throw "committed WAV fixture missing: $previewFixture" }
    $previewCopy = Join-Path $worker.SmokeTemp "preview-fixture-$PID.wav"
    Copy-Item $previewFixture $previewCopy -Force
    try {
        $probe = [StoneTextSmoke.PreviewProbe]::Play([string]$job.AppDir, $previewCopy, 10000)
    } finally {
        Remove-Item $previewCopy -Force -ErrorAction SilentlyContinue
        $previewCopyReleased = (-not (Test-Path $previewCopy))
    }
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'winmm-playback'; deviceCount = $probe.DeviceCount; bufferAccepted = $probe.BufferAccepted
            deviceFailure = [string]$probe.DeviceFailure
            deviceHost    = 'published StoneText.App.Audio.WinmmWaveOutDevice (production) hosted by the smoke worker'
            fixture       = 'tests/fixtures/audio/preview-fixture.wav (24 kHz mono 16-bit PCM), copied into the smoke temp'
        })
    Add-EvidenceStep -Steps $steps -Step (@{
            step = 'pcm-playback'; deviceCount = $probe.DeviceCount; renderDevicePresent = $renderDevicePresent
            openedWithoutFailure = $probe.OpenedWithoutFailure; failureMessage = [string]$probe.FailureMessage
            copyReleasedAfterClose = $previewCopyReleased
            playerHost             = 'published StoneText.App.Audio.WaveOutPreviewPlayer (production) hosted by the smoke worker'
            decode                 = 'bundled FFmpeg through the application''s own tool runner, to 24000 Hz mono 16-bit PCM'
            fixture                = 'tests/fixtures/audio/preview-fixture.wav (24 kHz mono 16-bit PCM), copied into the smoke temp'
            audibility             = 'audio plays on the default render device; the ghost desktop hides windows and input, not sound'
        })
}
