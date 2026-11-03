<#
.SYNOPSIS
    Verdict for the conversion resume and discard desktop-smoke scenario.
#>

# ConversionRecovery: one real book is imported, analysed, and cast through the v4 shell; its
# conversion is started and the application is hard-killed mid-synthesis, its committed audio is
# deliberately damaged, and the relaunched application opens Conversion and offers the unfinished
# conversion while Book, Review, and Casting stay readable behind the rail's lock. A file inside
# the analysis area is then held open, so the resume completes synthesis, export, and
# finalization but cannot delete that area: the run settles in the cleanup-pending state, which
# is where the blocking behaviour is observable. The verdict re-encodes only what a seam cannot
# see: both workers succeeded and every recorded step carries a decisive observation (the rail
# entries and lock marks, the cast the picker rows and Randomize produced, the offer and its
# reason, the cleanup failure line the screen shows, the exported parts' own probes, the fixture
# worker's synth log, the protected DATA-root files, the abandoned work tree, and the reclaimed
# fixture workers). The killed application's lock release, metadata copy identity, the finalized
# record's content, the resumed chunks' own bytes, and the exported parts' codec name, channel
# count, and sample rate belong to the workflow and output seams (FinalizationWorkflowTests,
# FinalizationRecoveryTests, ConversionRecoveryTests, OutputPolicyTests, OpusPartEncoderTests)
# and are not restated here. ConversionResumeTests owns the resume-request rule: the resume
# requests exactly the damaged plus missing chunks and leaves every intact chunk byte-identical.
function Invoke-ConversionRecoveryVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $startWorker = Get-VerdictStep -Steps $steps -Name 'worker-start'
    $recoverWorker = Get-VerdictStep -Steps $steps -Name 'worker-recover'
    $startSteps = if ($null -ne $startWorker) { $startWorker.steps } else { $null }
    $recoverSteps = if ($null -ne $recoverWorker) { $recoverWorker.steps } else { $null }

    $killedExit = Get-VerdictStep -Steps $steps -Name 'killed-app-exit'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $stragglers = Get-VerdictStep -Steps $steps -Name 'straggler-workers'
    $damage = Get-VerdictStep -Steps $steps -Name 'damage'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'
    $protected = Get-VerdictStep -Steps $steps -Name 'protected-after'
    $workTree = Get-VerdictStep -Steps $steps -Name 'work-tree'

    $importButton = Get-VerdictStep -Steps $startSteps -Name 'import-button-invoked'
    $bookInvoked = Get-VerdictStep -Steps $startSteps -Name 'book-invoked'
    $fileDialog = Get-VerdictStep -Steps $startSteps -Name 'file-dialog-accepted'
    $readinessBefore = Get-VerdictStep -Steps $startSteps -Name 'readiness-before-analysis'
    $analyzeClicked = Get-VerdictStep -Steps $startSteps -Name 'analyze-clicked'
    $workerRunning = Get-VerdictStep -Steps $startSteps -Name 'worker-python-running'
    $review = Get-VerdictStep -Steps $startSteps -Name 'review-rows'
    $merged = Get-VerdictStep -Steps $startSteps -Name 'review-merged'
    $workerGone = Get-VerdictStep -Steps $startSteps -Name 'analysis-worker-gone'
    $rail = Get-VerdictStep -Steps $startSteps -Name 'rail'
    $catalogFresh = Get-VerdictStep -Steps $startSteps -Name 'catalog-fresh'
    $castRoles = Get-VerdictStep -Steps $startSteps -Name 'cast-roles'
    $narrator = Get-VerdictStep -Steps $startSteps -Name 'narrator-assigned'
    $unknown = Get-VerdictStep -Steps $startSteps -Name 'unknown-assigned'
    $character = Get-VerdictStep -Steps $startSteps -Name 'character-assigned'
    $randomize = Get-VerdictStep -Steps $startSteps -Name 'randomize'
    $castReady = Get-VerdictStep -Steps $startSteps -Name 'cast-ready'
    $synthControls = Get-VerdictStep -Steps $startSteps -Name 'synth-controls'
    $conversionRail = Get-VerdictStep -Steps $startSteps -Name 'conversion-rail'
    $mid = Get-VerdictStep -Steps $startSteps -Name 'mid-synthesis'
    $kill = Get-VerdictStep -Steps $startSteps -Name 'kill'

    $offer = Get-VerdictStep -Steps $recoverSteps -Name 'offer-shown'
    $lock = Get-VerdictStep -Steps $recoverSteps -Name 'recovery-lock'
    $complete = Get-VerdictStep -Steps $recoverSteps -Name 'resume-complete'
    $blocked = Get-VerdictStep -Steps $recoverSteps -Name 'cleanup-blocked'
    $export = Get-VerdictStep -Steps $recoverSteps -Name 'export'
    $synthLog = Get-VerdictStep -Steps $recoverSteps -Name 'synth-log'
    $discard = Get-VerdictStep -Steps $recoverSteps -Name 'discard'
    $newImportButton = Get-VerdictStep -Steps $recoverSteps -Name 'import-button-invoked'
    $newBookInvoked = Get-VerdictStep -Steps $recoverSteps -Name 'book-invoked'
    $newFileDialog = Get-VerdictStep -Steps $recoverSteps -Name 'file-dialog-accepted'
    $postImport = Get-VerdictStep -Steps $recoverSteps -Name 'post-import'
    $windowClosed = Get-VerdictStep -Steps $recoverSteps -Name 'window-closed'

    $booknlpMarker = 'workers\booknlp\worker.py'
    $conversionWorkerMarker = 'workers\edge\worker.py'
    $fixedRoleIds = @('CastingRoleRow:narrator', 'CastingRoleRow:unknown-speaker', 'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')

    # One dictionary-or-object reader: the in-process evidence holds ordered maps and the
    # committed sample holds JSON objects.
    function Get-RecoveryMapValue {
        param($Map, [string]$Key)
        if ($null -eq $Map) { return $null }
        if ($Map -is [System.Collections.IDictionary]) {
            if ($Map.Contains($Key)) { return $Map[$Key] }
            return $null
        }
        $property = $Map.PSObject.Properties[$Key]
        if ($null -eq $property) { return $null }
        return $property.Value
    }

    # ---- Both workers and both application exits; the killed run is a kill, not a clean exit. ----
    Add-VerdictFailure -Failed $Failed -Name 'worker-start.ok' `
        -Condition ($null -ne $startWorker -and [bool]$startWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'worker-recover.ok' `
        -Condition ($null -ne $recoverWorker -and [bool]$recoverWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'killed-app-exit.killed' `
        -Condition ($null -ne $killedExit -and [bool]$killedExit.killed)

    # ---- The staged catalog is the deterministic fixture; the live service was not exercised. ----
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.fixtureWorkerPresent' `
        -Condition ($null -ne $staging -and [bool]$staging.fixtureWorkerPresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.modeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.modeFilePresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.synthModeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.synthModeFilePresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.mode' `
        -Condition ($null -ne $staging -and [string]$staging.mode -eq 'mixed')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.synthModeFile' `
        -Condition ($null -ne $staging -and [string]$staging.synthModeFile -eq 'synthesize-mp3')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.synthDelayMs' `
        -Condition ($null -ne $staging -and [string]$staging.synthDelayMs -eq '0')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.liveServiceExercised' `
        -Condition ($null -ne $staging -and -not [bool]$staging.liveServiceExercised)

    # ---- The interrupted run: the picker import, the real offline analysis (the analysis worker
    # ---- is the one waited on, never a warm-up worker), the merge, and the rail. ----
    Add-VerdictFailure -Failed $Failed -Name 'import-button-invoked.present' `
        -Condition ($null -ne $importButton)
    Add-VerdictFailure -Failed $Failed -Name 'book-invoked.present' `
        -Condition ($null -ne $bookInvoked)
    Add-VerdictFailure -Failed $Failed -Name 'file-dialog-accepted.present' `
        -Condition ($null -ne $fileDialog)
    Add-VerdictFailure -Failed $Failed -Name 'readiness-before-analysis.text' `
        -Condition ($null -ne $readinessBefore -and ([string]$readinessBefore.text) -like 'Not ready:*')
    Add-VerdictFailure -Failed $Failed -Name 'readiness-before-analysis.bookStatus' `
        -Condition ($null -ne $readinessBefore -and ([string]$readinessBefore.bookStatus) -match '^\d+ of \d+ chapters included$')
    Add-VerdictFailure -Failed $Failed -Name 'readiness-before-analysis.rail' `
        -Condition ($null -ne $readinessBefore -and $null -ne $readinessBefore.rail -and
        [string]$readinessBefore.rail.rail -eq 'RailCasting' -and
        [string]$readinessBefore.rail.marker -eq 'CastingHeader' -and
        @($readinessBefore.rail.otherScreenMarkers).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'analyze-clicked.present' `
        -Condition ($null -ne $analyzeClicked)
    Add-VerdictFailure -Failed $Failed -Name 'worker-python-running.marker' `
        -Condition ($null -ne $workerRunning -and [string]$workerRunning.marker -eq $booknlpMarker)
    Add-VerdictFailure -Failed $Failed -Name 'worker-python-running.workers' `
        -Condition ($null -ne $workerRunning -and @($workerRunning.workers).Count -ge 1 -and
        @(@($workerRunning.workers) | Where-Object { ([string]$_).ToLowerInvariant().Contains('workers\booknlp\worker.py') }).Count -eq @($workerRunning.workers).Count)
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.count' `
        -Condition ($null -ne $review -and [int]$review.count -ge 2)
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.names' `
        -Condition ($null -ne $review -and @($review.names).Count -eq [int]$review.count -and
        @(@($review.names) | Where-Object { [string]::IsNullOrWhiteSpace([string]$_) }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.summaries' `
        -Condition ($null -ne $review -and @($review.summaries).Count -eq [int]$review.count -and
        @(@($review.summaries) | Where-Object { ([string]$_) -notmatch '^\d+\. ' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.rail' `
        -Condition ($null -ne $review -and $null -ne $review.rail -and [string]$review.rail.rail -eq 'RailReview' -and
        @($review.rail.otherScreenMarkers).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'review-merged' `
        -Condition ($null -ne $merged -and [int]$merged.rowsBefore -ge 2 -and [int]$merged.rowsAfter -eq 1 -and
        -not [string]::IsNullOrWhiteSpace([string]$merged.mergedName))
    Add-VerdictFailure -Failed $Failed -Name 'analysis-worker-gone.marker' `
        -Condition ($null -ne $workerGone -and [string]$workerGone.marker -eq $booknlpMarker)
    Add-VerdictFailure -Failed $Failed -Name 'analysis-worker-gone.workerGone' `
        -Condition ($null -ne $workerGone -and [bool]$workerGone.workerGone)

    # The rail entries are the four screens, each showing its own marker and no other screen's,
    # with the four status lines and no rail lock while the book is editable.
    $railEntries = @()
    if ($null -ne $rail) { $railEntries = @($rail.entries) }
    $railIds = @($railEntries | ForEach-Object { [string]$_.rail })
    Add-VerdictFailure -Failed $Failed -Name 'rail.entries' `
        -Condition (($railIds -join ',') -eq 'RailBook,RailReview,RailConversion,RailCasting' -and
        @($railEntries | Where-Object { @($_.otherScreenMarkers).Count -ne 0 }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'rail.state' `
        -Condition ($null -ne $rail -and $null -ne $rail.state -and
        [string]$rail.state.bookStatus -match '^\d+ of \d+ chapters included$' -and
        [string]$rail.state.reviewStatus -match '\d+ characters?' -and
        -not [bool]$rail.state.bookLocked -and -not [bool]$rail.state.reviewLocked -and
        -not [bool]$rail.state.castingLocked)

    # The fixture catalog's default US+UK set, served by the fixture worker's own log.
    $freshIds = @()
    if ($null -ne $catalogFresh) { $freshIds = @($catalogFresh.uiVoiceIds) }
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.refreshRan' `
        -Condition ($null -ne $catalogFresh -and [bool]$catalogFresh.refreshRan)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.catalogOutcome' `
        -Condition ($null -ne $catalogFresh -and [string]$catalogFresh.catalogOutcome -match '^voices=\d+$')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.voices' `
        -Condition (@($freshIds | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and
        @($freshIds | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.readiness' `
        -Condition ($null -ne $catalogFresh -and ([string]$catalogFresh.readiness) -like 'Not ready:*')

    # The role list holds the four fixed rows and the one merged character; selecting each row
    # retargets the shared picker to its display name.
    $characterRoleIds = @()
    if ($null -ne $castRoles) { $characterRoleIds = @($castRoles.characterRoleIds) }
    $pickerTitles = if ($null -ne $castRoles) { $castRoles.pickerTitles } else { $null }
    $pickerOk = ($null -ne $pickerTitles)
    foreach ($pair in @(
            @('CastingRoleRow:narrator', 'Narrator'),
            @('CastingRoleRow:unknown-speaker', 'Unknown speaker'),
            @('CastingRoleRow:fallback-female', 'Fallback female'),
            @('CastingRoleRow:fallback-male', 'Fallback male'))) {
        if (-not ([string](Get-RecoveryMapValue $pickerTitles $pair[0])).Contains($pair[1])) { $pickerOk = $false }
    }
    if ($characterRoleIds.Count -eq 1 -and $null -ne $castRoles.characterNames -and @($castRoles.characterNames).Count -eq 1) {
        if (-not ([string](Get-RecoveryMapValue $pickerTitles $characterRoleIds[0])).Contains([string]$castRoles.characterNames[0])) { $pickerOk = $false }
    }
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.roleRowIds' `
        -Condition ($null -ne $castRoles -and @($castRoles.roleRowIds).Count -ge 5 -and
        @($fixedRoleIds | Where-Object { @($castRoles.roleRowIds) -notcontains $_ }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.characterRoleIds' `
        -Condition ($characterRoleIds.Count -eq 1 -and $fixedRoleIds -notcontains $characterRoleIds[0])
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.pickerTitles' `
        -Condition ($pickerOk -and @($castRoles.characterNames).Count -eq 1 -and
        -not [string]::IsNullOrWhiteSpace([string]$castRoles.characterNames[0]))

    # The manual cast: three distinct fixture catalog voices on the three speaking roles.
    Add-VerdictFailure -Failed $Failed -Name 'narrator-assigned.assignment' `
        -Condition ($null -ne $narrator -and (
            [string]$narrator.assignment -eq 'en-US-AriaNeural (edge)' -or
            [string]$narrator.assignment -eq '[F] Edge-Aria'))
    Add-VerdictFailure -Failed $Failed -Name 'unknown-assigned.assignment' `
        -Condition ($null -ne $unknown -and (
            [string]$unknown.assignment -eq 'en-GB-RyanNeural (edge)' -or
            [string]$unknown.assignment -eq '[M] Edge-Ryan'))
    Add-VerdictFailure -Failed $Failed -Name 'character-assigned.assignment' `
        -Condition ($null -ne $character -and (
            [string]$character.assignment -eq 'en-AU-NatashaNeural (edge)' -or
            [string]$character.assignment -eq '[F] Edge-Natasha'))

    # Randomize filled exactly the reserved fallback rows the Edge cast requires, automatically,
    # and left every manual choice in place.
    $randomizeRoles = @()
    if ($null -ne $randomize) { $randomizeRoles = @($randomize.roles) }
    $randomizeFallbacks = @($randomizeRoles | Where-Object { [string]$_.roleId -like '*fallback*' })
    Add-VerdictFailure -Failed $Failed -Name 'randomize.promisedCount' `
        -Condition ($null -ne $randomize -and [int]$randomize.promisedCount -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'randomize.filledCount' `
        -Condition ($null -ne $randomize -and [int]$randomize.filledCount -ge 1 -and
        [int]$randomize.filledCount -le [int]$randomize.promisedCount)
    Add-VerdictFailure -Failed $Failed -Name 'randomize.fallbacks' `
        -Condition ($randomizeFallbacks.Count -eq 2 -and
        @($randomizeFallbacks | Where-Object { [string]$_.provenance -ne 'auto' }).Count -eq 0 -and
        @($randomizeFallbacks | Where-Object { [string]$_.assignment -eq 'not chosen' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'randomize.preservedManualChoices' `
        -Condition ($null -ne $randomize -and [int]$randomize.preservedManualChoices -eq 3 -and
        @($randomizeRoles | Where-Object { [string]$_.roleId -notlike '*fallback*' -and [string]$_.provenance -ne 'yours' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'randomize.blockedText' `
        -Condition ($null -ne $randomize -and [string]::IsNullOrEmpty([string]$randomize.blockedText))
    Add-VerdictFailure -Failed $Failed -Name 'cast-ready.readinessText' `
        -Condition ($null -ne $castReady -and [string]$castReady.readinessText -eq 'The cast is ready.')

    # The first run started on the Conversion screen with the slow synthesis controls in place.
    Add-VerdictFailure -Failed $Failed -Name 'synth-controls' `
        -Condition ($null -ne $synthControls -and [string]$synthControls.mode -eq 'synthesize-slow' -and
        [string]$synthControls.delayMs -eq '4000')
    Add-VerdictFailure -Failed $Failed -Name 'conversion-rail.entry' `
        -Condition ($null -ne $conversionRail -and [string]$conversionRail.entry.rail -eq 'RailConversion' -and
        [string]$conversionRail.entry.marker -eq 'StartConvertingButton' -and
        @($conversionRail.entry.otherScreenMarkers).Count -eq 0)

    # The kill landed while the status said synthesizing with at least three chunks committed.
    Add-VerdictFailure -Failed $Failed -Name 'mid-synthesis.committedCount' `
        -Condition ($null -ne $mid -and [int]$mid.committedCount -ge 3)
    Add-VerdictFailure -Failed $Failed -Name 'mid-synthesis.statusText' `
        -Condition ($null -ne $mid -and ([string]$mid.statusText) -like 'Synthesizing speech:*')
    Add-VerdictFailure -Failed $Failed -Name 'mid-synthesis.committedIds' `
        -Condition ($null -ne $mid -and @($mid.committedIds).Count -eq [int]$mid.committedCount -and
        @($mid.committedIds | Sort-Object -Unique).Count -eq [int]$mid.committedCount)
    Add-VerdictFailure -Failed $Failed -Name 'kill.killed' `
        -Condition ($null -ne $kill -and [bool]$kill.killed -and
        ($null -eq $mid -or [int]$kill.committedCount -eq [int]$mid.committedCount))

    # ---- The interrupted run's fixture workers were named and reclaimed, and the damage is a
    # ---- three-way split of the frozen chunk list. ----
    Add-VerdictFailure -Failed $Failed -Name 'straggler-workers.marker' `
        -Condition ($null -ne $stragglers -and [string]$stragglers.marker -eq $conversionWorkerMarker -and
        @(@($stragglers.pidsAfterKill) | Where-Object { $null -eq $_ -or [int]$_ -le 0 }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'straggler-workers.settled' `
        -Condition ($null -ne $stragglers -and [bool]$stragglers.settled -and
        @($stragglers.pidsRemaining).Count -eq 0 -and
        [double]$stragglers.settledSeconds -ge 0 -and [double]$stragglers.settledSeconds -le 90)
    $damagedIds = @()
    $intactIds = @()
    $missingIds = @()
    if ($null -ne $damage) {
        $damagedIds = @($damage.damagedIds)
        $intactIds = @($damage.intactIds)
        $missingIds = @($damage.missingIds)
    }
    Add-VerdictFailure -Failed $Failed -Name 'damage.conversionId' `
        -Condition ($null -ne $damage -and -not [string]::IsNullOrWhiteSpace([string]$damage.conversionId) -and
        [string]$damage.conversionId -eq [string]$damage.workTreeName)
    Add-VerdictFailure -Failed $Failed -Name 'damage.chunkSets' `
        -Condition ($null -ne $damage -and $damagedIds.Count -eq 2 -and $intactIds.Count -ge 1 -and
        $missingIds.Count -ge 1 -and
        [int]$damage.committedAtKill -eq ($damagedIds.Count + $intactIds.Count) -and
        [int]$damage.totalChunks -eq ($damagedIds.Count + $intactIds.Count + $missingIds.Count) -and
        @($damagedIds | Where-Object { $intactIds -contains $_ -or $missingIds -contains $_ }).Count -eq 0)

    # ---- The launch: the Conversion screen holds the offer and the lock, and the other three
    # ---- screens stay readable behind the rail's one reason line. ----
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.notice' `
        -Condition ($null -ne $offer -and -not [string]::IsNullOrWhiteSpace([string]$offer.notice))
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.noticeNamesBook' `
        -Condition ($null -ne $offer -and [bool]$offer.noticeNamesBook)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.importEnabled' `
        -Condition ($null -ne $offer -and -not [bool]$offer.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.resumeButtonPresent' `
        -Condition ($null -ne $offer -and [bool]$offer.resumeButtonPresent)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.discardButtonPresent' `
        -Condition ($null -ne $offer -and [bool]$offer.discardButtonPresent)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.workTree' `
        -Condition ($null -ne $offer -and [int]$offer.workTreeCount -eq 1 -and
        -not [string]::IsNullOrWhiteSpace([string]$offer.workTreeName))
    $lockRailState = if ($null -ne $lock) { $lock.railState } else { $null }
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.conversionEntry' `
        -Condition ($null -ne $lock -and $null -ne $lock.conversionEntry -and
        [string]$lock.conversionEntry.rail -eq 'RailConversion' -and
        [string]$lock.conversionEntry.marker -eq 'StartConvertingButton' -and
        @($lock.conversionEntry.otherScreenMarkers).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.notice' `
        -Condition ($null -ne $lock -and [string]$lock.notice -eq [string]$offer.notice)
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.lockedNotice' `
        -Condition ($null -ne $lock -and ([string]$lock.lockedNotice) -match '(?i)unfinished conversion')
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.railLocks' `
        -Condition ($null -ne $lockRailState -and [bool]$lockRailState.bookLocked -and
        [bool]$lockRailState.reviewLocked -and [bool]$lockRailState.castingLocked -and
        -not [string]::IsNullOrWhiteSpace([string]$lockRailState.lockReason) -and
        [string]$lockRailState.lockReason -eq [string]$lock.lockedNotice)
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.bookEntry' `
        -Condition ($null -ne $lock -and $null -ne $lock.bookEntry -and
        [string]$lock.bookEntry.marker -eq 'ImportButton' -and
        @($lock.bookEntry.otherScreenMarkers).Count -eq 0 -and
        -not [bool]$lock.importEnabled -and [string]::IsNullOrEmpty([string]$lock.bookFailure))
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.reviewEntry' `
        -Condition ($null -ne $lock -and $null -ne $lock.reviewEntry -and
        [string]$lock.reviewEntry.marker -eq 'RenameReviewButton' -and
        @($lock.reviewEntry.otherScreenMarkers).Count -eq 0 -and [int]$lock.reviewRowCount -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.castingEntry' `
        -Condition ($null -ne $lock -and $null -ne $lock.castingEntry -and
        [string]$lock.castingEntry.marker -eq 'CastingHeader' -and
        @($lock.castingEntry.otherScreenMarkers).Count -eq 0 -and
        @($lock.roleRowIds).Count -eq 0 -and
        [string]$lock.roleListPrompt -eq 'Import a book to cast' -and
        ([string]$lock.readinessText) -like 'Not ready:*')
    Add-VerdictFailure -Failed $Failed -Name 'recovery-lock.returnEntry' `
        -Condition ($null -ne $lock -and $null -ne $lock.returnEntry -and
        [string]$lock.returnEntry.rail -eq 'RailConversion' -and
        @($lock.returnEntry.otherScreenMarkers).Count -eq 0)

    # ---- Resume completed the whole snapshot, exported the book, and settled cleanup-pending
    # ---- with one failure the screen itself names. ----
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.statusText' `
        -Condition ($null -ne $complete -and ([string]$complete.statusText) -like 'Cleanup pending:*')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.allCommitted' `
        -Condition ($null -ne $complete -and [int]$complete.recoveryChunkCount -gt 0 -and
        [int]$complete.recoveryChunkCount -eq [int]$complete.snapshotChunkCount -and
        ($null -eq $damage -or [int]$complete.recoveryChunkCount -eq [int]$damage.totalChunks))
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.failureStage' `
        -Condition ($null -ne $complete -and [string]$complete.failureStage -eq 'cleanup')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.failureReason' `
        -Condition ($null -ne $complete -and ([string]$complete.failureReason) -match 'cleanup-lock')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.failureText' `
        -Condition ($null -ne $complete -and ([string]$complete.failureText) -match 'Cleanup failed' -and
        ([string]$complete.failureText) -match 'cleanup-lock')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.partCount' `
        -Condition ($null -ne $complete -and [int]$complete.partCount -ge 1)

    # ---- The pending state keeps everything it must and refuses another conversion. ----
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.workTreePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.workTreePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.noticePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.noticePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.noticeNamesRemedy' `
        -Condition ($null -ne $blocked -and
        (([string]$blocked.noticeText) -match '(?i)cleanup') -and
        (([string]$blocked.noticeText) -match '(?i)resume|discard'))
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.lockedNotice' `
        -Condition ($null -ne $blocked -and ([string]$blocked.lockedNotice) -match '(?i)unfinished conversion')
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.startEnabled' `
        -Condition ($null -ne $blocked -and -not [bool]$blocked.startEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.railLocks' `
        -Condition ($null -ne $blocked -and $null -ne $blocked.railState -and
        [bool]$blocked.railState.bookLocked -and [bool]$blocked.railState.reviewLocked -and
        [bool]$blocked.railState.castingLocked)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.resumePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.resumePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.discardPresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.discardPresent)

    # ---- Export produced the planned parts through the bundled FFmpeg. ----
    $partList = if ($null -ne $export) { @($export.parts) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'export.statusText' `
        -Condition ($null -ne $export -and ([string]$export.statusText) -like 'Cleanup pending:*')
    Add-VerdictFailure -Failed $Failed -Name 'export.ffprobePresent' `
        -Condition ($null -ne $export -and [bool]$export.ffprobePresent)
    Add-VerdictFailure -Failed $Failed -Name 'export.bookFolderPresent' `
        -Condition ($null -ne $export -and [bool]$export.bookFolderPresent)
    Add-VerdictFailure -Failed $Failed -Name 'export.partCount' `
        -Condition ($null -ne $export -and $partList.Count -ge 1 -and
        $partList.Count -eq [int]$export.recoveryPartCount -and
        @($export.partFileNames).Count -eq $partList.Count)
    foreach ($part in $partList) {
        # The part's own probe is a live observation: it decodes, in the Ogg container, to
        # non-empty Opus audio. Codec constants, channels, and sample rate are the output seam's
        # contract (OutputPolicyTests, OpusPartEncoderTests), not restated here.
        Add-VerdictFailure -Failed $Failed -Name ('export.part.' + [string]$part.fileName) -Condition (
            [bool]$part.probeOk -and
            [string]$part.container -match 'ogg' -and
            [string]$part.codec -eq 'opus' -and
            [double]$part.durationSeconds -gt 0 -and
            [string]::IsNullOrEmpty([string]$part.error))
    }
    Add-VerdictFailure -Failed $Failed -Name 'export.nativeChunkCount' `
        -Condition ($null -ne $export -and [int]$export.nativeChunkCount -eq [int]$export.snapshotChunkCount)
    Add-VerdictFailure -Failed $Failed -Name 'export.tempFiles' `
        -Condition ($null -ne $export -and @($export.tempFiles).Count -eq 0)

    # ---- The fixture log names exactly the damaged plus missing chunks and no intact one. ----
    $requested = @()
    if ($null -ne $synthLog) { $requested = @($synthLog.requestedIds) }
    $expected = @()
    if ($null -ne $synthLog) { $expected = @($synthLog.expectedIds) }
    Add-VerdictFailure -Failed $Failed -Name 'synth-log.requestedIds' `
        -Condition ($null -ne $synthLog -and [string]$synthLog.marker -eq $conversionWorkerMarker -and
        $expected.Count -ge 1 -and (@($requested | Sort-Object) -join ',') -eq (@($expected | Sort-Object) -join ',') -and
        @($requested | Where-Object { $intactIds -contains $_ }).Count -eq 0 -and
        @($expected | Where-Object { $damagedIds -notcontains $_ -and $missingIds -notcontains $_ }).Count -eq 0)

    # ---- Discard deleted exactly the abandoned work tree and nothing else. ----
    Add-VerdictFailure -Failed $Failed -Name 'discard.workTreeGone' `
        -Condition ($null -ne $discard -and [bool]$discard.workTreeGone)
    Add-VerdictFailure -Failed $Failed -Name 'discard.noticeGone' `
        -Condition ($null -ne $discard -and [bool]$discard.noticeGone)
    Add-VerdictFailure -Failed $Failed -Name 'discard.importEnabled' `
        -Condition ($null -ne $discard -and [bool]$discard.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'discard.workTreeName' `
        -Condition ($null -ne $discard -and $null -ne $damage -and
        [string]$discard.workTreeName -eq [string]$damage.workTreeName)
    Add-VerdictFailure -Failed $Failed -Name 'discard.remainingWorkTrees' `
        -Condition ($null -ne $discard -and @($discard.remainingWorkTrees).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'discard.rail' `
        -Condition ($null -ne $discard -and $null -ne $discard.rail -and
        [string]$discard.rail.rail -eq 'RailBook' -and @($discard.rail.otherScreenMarkers).Count -eq 0)
    $discardProtected = if ($null -ne $discard) { @($discard.protectedPaths) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'discard.protectedPaths' `
        -Condition ($discardProtected.Count -gt 0)
    foreach ($entry in $discardProtected) {
        Add-VerdictFailure -Failed $Failed -Name ('discard.protected.' + [string]$entry.relative) `
            -Condition ([bool]$entry.exists -and [long]$entry.bytes -gt 0)
    }

    # ---- The DATA root kept its protected files with the exact bytes that were seeded. ----
    $protectedPaths = if ($null -ne $protected) { @($protected.paths) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'protected-after.paths' `
        -Condition ($protectedPaths.Count -gt 0)
    foreach ($entry in $protectedPaths) {
        Add-VerdictFailure -Failed $Failed -Name ('protected-after.' + [string]$entry.relative) `
            -Condition ([bool]$entry.exists -and [bool]$entry.matchesSeed)
    }
    # This criterion is the scenario record's mutation target: an abandoned tree still present
    # after the discard and a new import is the failure the sample and its corruption encode.
    Add-VerdictFailure -Failed $Failed -Name 'work-tree.abandonedTreePresent' `
        -Condition ($null -ne $workTree -and -not [bool]$workTree.abandonedTreePresent)
    Add-VerdictFailure -Failed $Failed -Name 'work-tree.remainingWorkTrees' `
        -Condition ($null -ne $workTree -and @($workTree.remainingWorkTrees).Count -eq 0)

    # ---- The source book survived the discard: a new import through the picker renders rows. ----
    Add-VerdictFailure -Failed $Failed -Name 'post-import.rows' `
        -Condition ($null -ne $postImport -and [int]$postImport.rows -ge 1 -and
        @($postImport.names).Count -eq [int]$postImport.rows -and
        @(@($postImport.names) | Where-Object { ([string]$_) -notmatch '^\d+: ' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'post-import.workTrees' `
        -Condition ($null -ne $postImport -and @($postImport.workTrees).Count -ge 1 -and
        ($null -eq $damage -or @($postImport.workTrees) -notcontains [string]$damage.workTreeName))
    Add-VerdictFailure -Failed $Failed -Name 'post-import.import' `
        -Condition ($null -ne $newImportButton -and $null -ne $newBookInvoked -and $null -ne $newFileDialog)

    # ---- The run's own window closed, so the app exit is the window's exit, and nothing is
    # ---- left running. ----
    Add-VerdictFailure -Failed $Failed -Name 'window-closed.present' `
        -Condition ($null -ne $windowClosed)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)
}
