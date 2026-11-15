<#
.SYNOPSIS
    Verdicts for the Edge preview and the manual/automatic casting desktop-smoke scenarios.

.DESCRIPTION
    Every function is a pure verdict: it reads the evidence document it is given, appends
    every failed criterion name to $Failed, and never throws on a missing step.

    The parent records only observations: the nested worker document, the application exit
    code, the leftover worker pids, and the staged fixture-catalog presence booleans, and this
    seam decides the smoke's PASS/FAIL and its process exit code from them. The MP3 profile
    (container, sample rate, channel mode, bitrate) is the product contract that
    EdgeNativeAudioContractTests owns, so no criterion here restates it.
#>

# EdgePreview: the one live-service scenario on the v4 shell. It observes what no seam can: the
# live catalog the startup read and the post-import refresh rendered (rows, voice ids, revision),
# the render device, the warm-up pass's line, a real drop, the Replace bar in front of a cast, a
# live miss that shows Preparing then plays, a stop, the cached replay, the keyboard path, the
# spoken role/picker/live-region names, the worker lifetimes, and the live MP3's bytes. The live
# service and a render device are failing prerequisites when absent, never a silent pass. The MP3
# profile is EdgeNativeAudioContractTests'; the hit/miss/stop rules PreviewAuditionTests'; the
# caching and warm-up rules PreviewCacheTests' and PreviewWarmupTests'; the Replace and import
# gates MainWindowViewModelTests'; the keyboard column rule VoicePickerColumnsTests'.
function Invoke-EdgePreviewVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $top = @{}
    foreach ($name in @('app-exit', 'orphan-workers', 'live-catalog')) { $top[$name] = Get-VerdictStep -Steps $steps -Name $name }
    $inner = @{}
    foreach ($name in @('media-device', 'warmup', 'rail', 'drop-import', 'drop-mechanism', 'worker-exited-before-casting', 'randomize-auto', 'replace-staged', 'replace-dismissed', 'replace-restaged-by-drop', 'replace-accepted', 'preview-miss', 'preview-stop', 'preview-hit', 'keyboard', 'accessible-names', 'workers-gone', 'format-probe')) {
        $inner[$name] = Get-VerdictStep -Steps $workerSteps -Name $name
    }

    # The derived reads: the miss label order, the rail entries, and the spoken roles.
    $missLabels = if ($null -ne $inner['preview-miss']) { @($inner['preview-miss'].labels) } else { @() }
    $preparingIndex = -1; $stopIndex = -1
    for ($index = 0; $index -lt $missLabels.Count; $index++) {
        if ([string]$missLabels[$index] -eq 'Preparing' -and $preparingIndex -lt 0) { $preparingIndex = $index }
        if ([string]$missLabels[$index] -eq 'Stop' -and $stopIndex -lt 0) { $stopIndex = $index }
    }
    $railEntries = if ($null -ne $inner['rail']) { @($inner['rail'].entries) } else { @() }
    $roles = if ($null -ne $inner['accessible-names']) { @($inner['accessible-names'].roles) } else { @() }
    $markedRoles = @($roles | Where-Object { [string]$_.provenance -ne '' })

    # Every criterion, one per line; all of them are collected, none short-circuits.
    $checks = [ordered]@{
        'worker.ok'                               = ($null -ne $worker -and [bool]$worker.ok)
        'app-exit.exitCode'                       = ($null -ne $top['app-exit'] -and $null -ne $top['app-exit'].exitCode -and [int]$top['app-exit'].exitCode -eq 0)
        'orphan-workers.pids'                     = ($null -ne $top['orphan-workers'] -and $null -ne $top['orphan-workers'].pids -and @($top['orphan-workers'].pids).Count -eq 0)
        'live-catalog.uiRowCount'                 = ($null -ne $top['live-catalog'] -and [int]$top['live-catalog'].uiRowCount -gt 0)
        'live-catalog.uiVoiceIds'                 = ($null -ne $top['live-catalog'] -and @($top['live-catalog'].uiVoiceIds).Count -gt 0)
        'live-catalog.sourceRevision'             = ($null -ne $top['live-catalog'] -and -not [string]::IsNullOrWhiteSpace([string]$top['live-catalog'].sourceRevision))
        'live-catalog.renderDevicePresent'        = ($null -ne $top['live-catalog'] -and [bool]$top['live-catalog'].renderDevicePresent)
        'live-catalog.fixtureWorkerAbsent'        = ($null -ne $top['live-catalog'] -and -not [bool]$top['live-catalog'].fixtureWorkerPresent)
        'live-catalog.mechanism'                  = ($null -ne $top['live-catalog'] -and [string]$top['live-catalog'].mechanism -match 'live Edge')
        'live-catalog.noCatalogProblem'           = ($null -ne $top['live-catalog'] -and [string]::IsNullOrWhiteSpace([string]$top['live-catalog'].catalogProblem))
        'media-device.renderDevicePresent'        = ($null -ne $inner['media-device'] -and [bool]$inner['media-device'].renderDevicePresent)
        'warmup.progressText'                     = ($null -ne $inner['warmup'] -and [string]$inner['warmup'].progressText -match 'Preparing previews: \d+ of [1-9]\d*\.' -and [int]$inner['warmup'].total -gt 0 -and [int]$inner['warmup'].completed -ge 0)
        'rail.entries'                            = ($railEntries.Count -eq 4)
        'rail.singleScreen'                       = ($railEntries.Count -eq 4 -and @($railEntries | Where-Object { @($_.otherScreenMarkers).Count -ne 0 }).Count -eq 0)
        'rail.castingMarker'                      = ($railEntries.Count -eq 4 -and [string]$railEntries[3].marker -eq 'CastingHeader')
        'rail.statusLines'                        = ($null -ne $inner['rail'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.bookStatus) -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.reviewStatus) -and @('Ready', 'Not ready') -contains [string]$inner['rail'].state.castingStatus -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.conversionStatus))
        'rail.noGhostLock'                        = ($null -ne $inner['rail'] -and -not [bool]$inner['rail'].state.bookLocked -and -not [bool]$inner['rail'].state.castingLocked)
        'drop-import.mechanism'                   = ($null -ne $inner['drop-import'] -and [string]$inner['drop-import'].mechanism -match '^WM_DROPFILES')
        'drop-import.bookStatus'                  = ($null -ne $inner['drop-import'] -and [string]$inner['drop-import'].bookStatus -match '^\d+ of \d+ chapters included$')
        'drop-import.analyzeEnabled'              = ($null -ne $inner['drop-import'] -and [bool]$inner['drop-import'].analyzeEnabled)
        'drop-import.noFailureLine'               = ($null -ne $inner['drop-import'] -and [string]::IsNullOrEmpty([string]$inner['drop-import'].failureText))
        'drop-mechanism.mechanism'                = ($null -ne $inner['drop-mechanism'] -and [string]$inner['drop-mechanism'].mechanism -match 'WM_DROPFILES')
        'drop-mechanism.rejected'                 = ($null -ne $inner['drop-mechanism'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['drop-mechanism'].rejected))
        'worker-exited-before-casting.workerGone' = ($null -ne $inner['worker-exited-before-casting'] -and [bool]$inner['worker-exited-before-casting'].workerGone)
        'randomize-auto.countText'                = ($null -ne $inner['randomize-auto'] -and [string]$inner['randomize-auto'].countBeforePress -match '^Randomize will fill [1-9]\d* roles?\.$')
        'randomize-auto.autoRoles'                = ($null -ne $inner['randomize-auto'] -and [int]$inner['randomize-auto'].autoRoles -ge 1)
        'replace-staged.namesBothBooks'           = ($null -ne $inner['replace-staged'] -and [bool]$inner['replace-staged'].namesLiveBook -and [bool]$inner['replace-staged'].namesStagedBook)
        'replace-staged.castKept'                 = ($null -ne $inner['replace-staged'] -and [bool]$inner['replace-staged'].castUnchanged)
        'replace-dismissed.barClearedOnly'        = ($null -ne $inner['replace-dismissed'] -and [bool]$inner['replace-dismissed'].barCleared -and [bool]$inner['replace-dismissed'].castUnchanged)
        'replace-restaged-by-drop.castKept'       = ($null -ne $inner['replace-restaged-by-drop'] -and [bool]$inner['replace-restaged-by-drop'].castUnchanged -and [bool]$inner['replace-restaged-by-drop'].namesStagedBook)
        'replace-accepted.workReset'              = ($null -ne $inner['replace-accepted'] -and [bool]$inner['replace-accepted'].barCleared -and [bool]$inner['replace-accepted'].characterRowsGone -and [bool]$inner['replace-accepted'].castReset -and [bool]$inner['replace-accepted'].analyzeEnabled)
        'preview-miss.preparingThenPlay'          = ($null -ne $inner['preview-miss'] -and [bool]$inner['preview-miss'].preparingObserved -and [bool]$inner['preview-miss'].playingObserved -and $preparingIndex -ge 0 -and $stopIndex -gt $preparingIndex)
        'preview-miss.voiceId'                    = ($null -ne $inner['preview-miss'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['preview-miss'].voiceId) -and @($inner['preview-miss'].attempts).Count -ge 1)
        'preview-stop.stopped'                    = ($null -ne $inner['preview-stop'] -and [string]$inner['preview-stop'].playingBefore -eq 'Stop' -and [bool]$inner['preview-stop'].stopped)
        'preview-hit.noPreparing'                 = ($null -ne $inner['preview-hit'] -and [bool]$inner['preview-hit'].playingObserved -and -not [bool]$inner['preview-hit'].preparingObserved)
        'keyboard.arrowMovedFocus'                = ($null -ne $inner['keyboard'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['keyboard'].focusedAfterDown) -and [string]$inner['keyboard'].focusedAfterDown -ne [string]$inner['keyboard'].focusedFirst)
        'keyboard.spacePlayedAndStopped'          = ($null -ne $inner['keyboard'] -and @($inner['keyboard'].spacePlayLabels) -contains 'Stop' -and @($inner['keyboard'].spaceStopLabels) -contains 'Play')
        'keyboard.enterAssigned'                  = ($null -ne $inner['keyboard'] -and [string]$inner['keyboard'].assignmentAfterEnter -match '(\(edge\)|Edge-)')
        'accessible-names.roles'                  = ($markedRoles.Count -ge 3 -and @($markedRoles | Where-Object { [string]$_.accessibleName -notmatch 'auto|yours' }).Count -eq 0)
        'accessible-names.provenanceMarks'        = (@($markedRoles | Where-Object { [string]$_.accessibleName -match 'auto' }).Count -ge 1 -and @($markedRoles | Where-Object { [string]$_.accessibleName -match 'yours' }).Count -ge 1)
        'accessible-names.preferenceSource'       = (@($roles | Where-Object { [string]$_.accessibleName -match '\u00b7 (yours|from pronouns)' }).Count -ge 1)
        'accessible-names.holderRow'              = ($null -ne $inner['accessible-names'] -and [string]$inner['accessible-names'].holderRow.accessibleName -match 'held by ')
        'accessible-names.currentChoiceRow'       = ($null -ne $inner['accessible-names'] -and [bool]$inner['accessible-names'].currentChoiceRow.currentChoice)
        'accessible-names.liveRegion'             = ($null -ne $inner['accessible-names'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['accessible-names'].liveRegion))
        'workers-gone.workerGone'                 = ($null -ne $inner['workers-gone'] -and [bool]$inner['workers-gone'].workerGone)
        'format-probe.bytes'                      = ($null -ne $inner['format-probe'] -and [long]$inner['format-probe'].bytes -gt 0)
    }
    foreach ($criterion in $checks.Keys) { Add-VerdictFailure -Failed $Failed -Name $criterion -Condition ([bool]$checks[$criterion]) }
}

# CastingManual: the fixture-staged manual casting flow over the v4 shell. It observes only what
# a seam cannot see: the fixture staging, the real process tree and app exit, the rail that moves
# the one window between screens, the drop that is an import, the Replace bar that stands in front
# of a book that already holds work, the rendered role vector across two Randomize rounds and a
# manual choice, the preview cache hit/miss/stop sequence and the live region that speaks it, the
# keyboard path through a picker column, the spoken names of the role, picker, and live-region
# elements, the UIA-disabled reserved row, the rendered readiness verdict, the name and accent
# filter sweeps, the screen's catalog problem line that names a provider a partial refresh could
# not reach, and the fixture worker's own catalog log across an outage and a recovery. The seams
# own the rest: CastRolePickerTests owns the default US+UK pool, the accent filter, the struck
# reserved row, and the keyboard column rule; CastStateTests owns partial readiness, manual
# provenance, the reservation, and the held catalog across a failed refresh; CastingWorkflowTests
# owns the randomize round, its manual-choice rule, and the refresh outage that keeps the last
# catalog visible; PreviewAuditionTests owns the hit/miss/stop and lock rules; PreviewWarmupTests
# owns the pass's provider lanes; MainWindowViewModelTests owns the import gate and the Replace
# staging decision.
function Invoke-CastingManualVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'

    $rail = Get-VerdictStep -Steps $workerSteps -Name 'rail'
    $dropImport = Get-VerdictStep -Steps $workerSteps -Name 'drop-import'
    $dropMechanism = Get-VerdictStep -Steps $workerSteps -Name 'drop-mechanism'
    $dropRefused = Get-VerdictStep -Steps $workerSteps -Name 'drop-refused'
    $replaceStaged = Get-VerdictStep -Steps $workerSteps -Name 'replace-staged'
    $replaceDismissed = Get-VerdictStep -Steps $workerSteps -Name 'replace-dismissed'
    $replaceAccepted = Get-VerdictStep -Steps $workerSteps -Name 'replace-accepted'
    $gone = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-casting'
    $randomizeFirst = Get-VerdictStep -Steps $workerSteps -Name 'randomize-first'
    $randomizeSecond = Get-VerdictStep -Steps $workerSteps -Name 'randomize-second'
    $randomizeManual = Get-VerdictStep -Steps $workerSteps -Name 'randomize-preserves-manual'
    $previewHit = Get-VerdictStep -Steps $workerSteps -Name 'preview-hit'
    $previewMiss = Get-VerdictStep -Steps $workerSteps -Name 'preview-miss'
    $previewStop = Get-VerdictStep -Steps $workerSteps -Name 'preview-stop'
    $warmup = Get-VerdictStep -Steps $workerSteps -Name 'warmup'
    $keyboard = Get-VerdictStep -Steps $workerSteps -Name 'keyboard'
    $accessible = Get-VerdictStep -Steps $workerSteps -Name 'accessible-names'
    $accessibleAuto = Get-VerdictStep -Steps $workerSteps -Name 'accessible-auto'
    $reservation = Get-VerdictStep -Steps $workerSteps -Name 'reservation-attempt'
    $clean = Get-VerdictStep -Steps $workerSteps -Name 'reservation-clean-state'
    $firstReady = Get-VerdictStep -Steps $workerSteps -Name 'first-ready'
    $ukOff = Get-VerdictStep -Steps $workerSteps -Name 'filter-uk-off'
    $ukOn = Get-VerdictStep -Steps $workerSteps -Name 'filter-uk-on'
    $otherOff = Get-VerdictStep -Steps $workerSteps -Name 'filter-other-off'
    $nameFiltered = Get-VerdictStep -Steps $workerSteps -Name 'filter-name'
    $outage = Get-VerdictStep -Steps $workerSteps -Name 'catalog-outage-held'
    $restored = Get-VerdictStep -Steps $workerSteps -Name 'catalog-restored-held'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)
    # The live Edge service is replaced by the staged fixture worker and its per-spawn mode
    # file; both must be present for the catalog evidence to mean anything.
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.fixtureWorkerPresent' `
        -Condition ($null -ne $staging -and [bool]$staging.fixtureWorkerPresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.modeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.modeFilePresent)
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-casting.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)

    # The rail: every screen reached through its own entry, and the UIA tree showing only that
    # screen's marker afterwards. All four status lines are rendered and the casting line reports
    # the readiness gate as a word.
    $railEntries = if ($null -ne $rail) { @($rail.entries) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'rail.entries' `
        -Condition ($railEntries.Count -eq 4)
    Add-VerdictFailure -Failed $Failed -Name 'rail.singleScreen' `
        -Condition ($railEntries.Count -eq 4 -and @($railEntries | Where-Object { @($_.otherScreenMarkers).Count -ne 0 }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'rail.castingMarker' `
        -Condition ($railEntries.Count -eq 4 -and [string]$railEntries[3].marker -eq 'CastingHeader')
    Add-VerdictFailure -Failed $Failed -Name 'rail.statusLines' `
        -Condition ($null -ne $rail -and -not [string]::IsNullOrWhiteSpace([string]$rail.state.bookStatus) `
            -and -not [string]::IsNullOrWhiteSpace([string]$rail.state.reviewStatus) `
            -and @('Ready', 'Not ready') -contains [string]$rail.state.castingStatus `
            -and -not [string]::IsNullOrWhiteSpace([string]$rail.state.conversionStatus))
    Add-VerdictFailure -Failed $Failed -Name 'rail.noGhostLock' `
        -Condition ($null -ne $rail -and -not [bool]$rail.state.bookLocked -and -not [bool]$rail.state.castingLocked)

    # A drop with nothing in the way is an import: the Book line counts chapters, the Analyze gate
    # opens, and no failure line stands.
    Add-VerdictFailure -Failed $Failed -Name 'drop-import.mechanism' `
        -Condition ($null -ne $dropImport -and [string]$dropImport.mechanism -match '^WM_DROPFILES')
    Add-VerdictFailure -Failed $Failed -Name 'drop-import.bookStatus' `
        -Condition ($null -ne $dropImport -and [string]$dropImport.bookStatus -match '^\d+ of \d+ chapters included$')
    Add-VerdictFailure -Failed $Failed -Name 'drop-import.analyzeEnabled' `
        -Condition ($null -ne $dropImport -and [bool]$dropImport.analyzeEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'drop-import.noFailureLine' `
        -Condition ($null -ne $dropImport -and [string]::IsNullOrEmpty([string]$dropImport.failureText))
    Add-VerdictFailure -Failed $Failed -Name 'drop-mechanism.mechanism' `
        -Condition ($null -ne $dropMechanism -and [string]$dropMechanism.mechanism -match 'WM_DROPFILES')
    Add-VerdictFailure -Failed $Failed -Name 'drop-mechanism.rejected' `
        -Condition ($null -ne $dropMechanism -and -not [string]::IsNullOrWhiteSpace([string]$dropMechanism.rejected))

    # A drop while the analysis runs names the gate that held and changes nothing: no Replace bar,
    # the analysis still running, the Analyze gate still closed.
    Add-VerdictFailure -Failed $Failed -Name 'drop-refused.namesGate' `
        -Condition ($null -ne $dropRefused -and [string]$dropRefused.refusalText -match 'analysis')
    Add-VerdictFailure -Failed $Failed -Name 'drop-refused.nothingChanged' `
        -Condition ($null -ne $dropRefused -and [bool]$dropRefused.analysisRunning -and [bool]$dropRefused.analyzeStillGated `
            -and -not [bool]$dropRefused.replaceBarPresent)

    # The Replace bar stands in front of a book that holds a cast: both entries stage it, Not now
    # clears only the bar, and Replace clears the bar with the work it replaced.
    Add-VerdictFailure -Failed $Failed -Name 'replace-staged.namesBothBooks' `
        -Condition ($null -ne $replaceStaged -and [bool]$replaceStaged.namesLiveBook -and [bool]$replaceStaged.namesStagedBook)
    Add-VerdictFailure -Failed $Failed -Name 'replace-staged.castKept' `
        -Condition ($null -ne $replaceStaged -and [bool]$replaceStaged.castUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'replace-dismissed.barClearedOnly' `
        -Condition ($null -ne $replaceDismissed -and [bool]$replaceDismissed.barCleared -and [bool]$replaceDismissed.castUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'replace-accepted.workReset' `
        -Condition ($null -ne $replaceAccepted -and [bool]$replaceAccepted.barCleared -and [bool]$replaceAccepted.characterRowsGone `
            -and [bool]$replaceAccepted.castReset -and [bool]$replaceAccepted.analyzeEnabled)

    # One press fills every role without a manual choice (provenance "auto"), and the press states
    # what it would do before it runs. A second press opens the next round and changes the cast.
    Add-VerdictFailure -Failed $Failed -Name 'randomize-first.everyRoleFilled' `
        -Condition ($null -ne $randomizeFirst -and [int]$randomizeFirst.roleCount -ge 3 `
            -and [int]$randomizeFirst.rolesFilled -eq [int]$randomizeFirst.roleCount)
    Add-VerdictFailure -Failed $Failed -Name 'randomize-first.staticProvenance' `
        -Condition ($null -ne $randomizeFirst -and @($randomizeFirst.provenances | Where-Object { $_ -eq 'yours' }).Count -eq 4 `
            -and @($randomizeFirst.provenances | Where-Object { $_ -ne 'auto' -and $_ -ne 'yours' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'randomize-first.countText' `
        -Condition ($null -ne $randomizeFirst -and [string]$randomizeFirst.countBeforePress -match '^Randomize will fill [1-9]\d* roles?\.$')
    Add-VerdictFailure -Failed $Failed -Name 'randomize-second.changedCast' `
        -Condition ($null -ne $randomizeSecond -and [bool]$randomizeSecond.castChanged -and @($randomizeSecond.changedRoles).Count -gt 0)

    # A manual choice never moves: the narrator keeps the voice taken by hand, with its "yours"
    # mark, while the press fills the roles that still hold no manual choice.
    Add-VerdictFailure -Failed $Failed -Name 'randomize-preserves-manual.kept' `
        -Condition ($null -ne $randomizeManual -and [bool]$randomizeManual.keptManualChoice `
            -and [bool]$randomizeManual.manualProvenanceHeld -and [string]$randomizeManual.manualAssignment -match '(\(edge\)|Edge-)')
    Add-VerdictFailure -Failed $Failed -Name 'randomize-preserves-manual.othersMoved' `
        -Condition ($null -ne $randomizeManual -and @($randomizeManual.otherRolesMoved).Count -gt 0)

    # The warm-up pass settles on the shipped readiness surface: the readiness text names the
    # settled read while the problem and failure lines stay empty.
    Add-VerdictFailure -Failed $Failed -Name 'warmup.readinessText' `
        -Condition ($null -ne $warmup -and -not [string]::IsNullOrWhiteSpace([string]$warmup.readinessText) `
            -and [string]$warmup.catalogProblem -eq '' -and [string]$warmup.failureText -eq '' `
            -and [string]$warmup.surface -eq 'CastingReadiness')

    # Preview: a miss shows Preparing and then plays, a press on the playing voice stops it, and a
    # second press on the same voice is a hit that plays without Preparing.
    $missLabels = if ($null -ne $previewMiss) { @($previewMiss.labels) } else { @() }
    $missPreparingIndex = -1
    $missStopIndex = -1
    for ($index = 0; $index -lt $missLabels.Count; $index++) {
        if ([string]$missLabels[$index] -eq 'Preparing' -and $missPreparingIndex -lt 0) { $missPreparingIndex = $index }
        if ([string]$missLabels[$index] -eq 'Stop' -and $missStopIndex -lt 0) { $missStopIndex = $index }
    }
    Add-VerdictFailure -Failed $Failed -Name 'preview-miss.preparingThenPlay' `
        -Condition ($null -ne $previewMiss -and [bool]$previewMiss.preparingObserved -and [bool]$previewMiss.playingObserved `
            -and $missPreparingIndex -ge 0 -and $missStopIndex -gt $missPreparingIndex)
    Add-VerdictFailure -Failed $Failed -Name 'preview-stop.stopped' `
        -Condition ($null -ne $previewStop -and [string]$previewStop.playingBefore -eq 'Stop' -and [bool]$previewStop.stopped)
    Add-VerdictFailure -Failed $Failed -Name 'preview-hit.noPreparing' `
        -Condition ($null -ne $previewHit -and [bool]$previewHit.playingObserved -and -not [bool]$previewHit.preparingObserved)

    # The keyboard path: Down moves focus inside the column, Space starts and stops the focused
    # row's preview, and Enter takes that voice for the active role.
    Add-VerdictFailure -Failed $Failed -Name 'keyboard.arrowMovedFocus' `
        -Condition ($null -ne $keyboard -and -not [string]::IsNullOrWhiteSpace([string]$keyboard.focusedAfterDown) `
            -and [string]$keyboard.focusedAfterDown -ne [string]$keyboard.focusedFirst)
    Add-VerdictFailure -Failed $Failed -Name 'keyboard.spacePlayedAndStopped' `
        -Condition ($null -ne $keyboard -and @($keyboard.spacePlayLabels) -contains 'Stop' `
            -and @($keyboard.spaceStopLabels) -contains 'Play')
    Add-VerdictFailure -Failed $Failed -Name 'keyboard.enterAssigned' `
        -Condition ($null -ne $keyboard -and [string]$keyboard.assignmentAfterEnter -match '(\(edge\)|Edge-)')

    # The names the screen speaks: a role's name carries its assignment mark and preference
    # source, a picker row's name names its holder, and the live region carries the announcement.
    $accessibleRoles = if ($null -ne $accessible) { @($accessible.roles) } else { @() }
    $accessibleSpeaking = @($accessibleRoles | Where-Object { [string]$_.roleId -notlike '*fallback*' })
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.roles' `
        -Condition ($accessibleSpeaking.Count -ge 3 -and @($accessibleSpeaking | Where-Object { [string]$_.accessibleName -notmatch 'yours|auto' }).Count -eq 0)
    # The automatic pass's mark was read while it owned the roles; by the end every role is a
    # hand assignment, so its spoken "yours" is the other half of the mark.
    $autoRoles = if ($null -ne $accessibleAuto) { @($accessibleAuto.roles) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.provenanceMarks' `
        -Condition (@($autoRoles | Where-Object { [string]$_.accessibleName -match 'auto' }).Count -ge 1 `
            -and @($accessibleRoles | Where-Object { [string]$_.accessibleName -match 'yours' }).Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.preferenceSource' `
        -Condition (@($accessibleRoles | Where-Object { [string]$_.accessibleName -match 'Female \u00b7 yours' }).Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.holderRow' `
        -Condition ($null -ne $accessible -and [string]$accessible.holderRow.accessibleName -match 'held by ')
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.currentChoiceRow' `
        -Condition ($null -ne $accessible -and [bool]$accessible.currentChoiceRow.currentChoice)
    Add-VerdictFailure -Failed $Failed -Name 'accessible-names.liveRegion' `
        -Condition ($null -ne $accessible -and -not [string]::IsNullOrWhiteSpace([string]$accessible.liveRegion))

    # The fallback row reads refused and its select control UIA-disabled for another role, and the
    # state that produces it belongs to CastStateTests and CastRolePickerTests.
    $reservationState = if ($null -ne $reservation) { $reservation.state } else { $null }
    Add-VerdictFailure -Failed $Failed -Name 'reservation-attempt.state.selectDisabled' `
        -Condition ($null -ne $reservationState -and [bool]$reservationState.selectDisabled)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-attempt.state.invokeThrew' `
        -Condition ($null -ne $reservationState -and [bool]$reservationState.invokeThrew)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-clean-state.attemptedStillDisabled' `
        -Condition ($null -ne $clean -and [bool]$clean.attemptedStillDisabled)

    Add-VerdictFailure -Failed $Failed -Name 'first-ready.readinessText' `
        -Condition ($null -ne $firstReady -and [string]$firstReady.readinessText -eq 'The cast is ready.')

    # The picker offers one fixed table per role, narrowed by the accent selection and the name
    # filter only. Every off-filter row leaves the offer, including a held voice and the selected
    # role's own current voice, while the assignments and the readiness verdict stay untouched.
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.soniaHidden' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.soniaHidden -and [bool]$ukOff.ryanHidden -and [bool]$ukOff.readinessUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-on.soniaRestored' `
        -Condition ($null -ne $ukOn -and [bool]$ukOn.soniaRestored -and [bool]$ukOn.ownChoiceStillChecked)
    Add-VerdictFailure -Failed $Failed -Name 'filter-other-off.heldRowHidden' `
        -Condition ($null -ne $otherOff -and [bool]$otherOff.heldRowHidden -and [bool]$otherOff.assignmentRetained -and [bool]$otherOff.readinessUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'filter-name.narrowedAndCleared' `
        -Condition ($null -ne $nameFiltered -and [bool]$nameFiltered.ownChoiceHidden -and [bool]$nameFiltered.filterCleared `
            -and @($nameFiltered.filteredIds) -contains 'en-GB-RyanNeural')

    # The outage and the recovery are proven served, not clicked into nothing, by the fixture
    # worker's own catalog log: the outage must name the provider refusal, the recovery a
    # positive voice count. The held catalog and cast across the failed refresh belong to
    # CastStateTests.
    Add-VerdictFailure -Failed $Failed -Name 'catalog-outage-held.refreshRan' `
        -Condition ($null -ne $outage -and [bool]$outage.refreshRan)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-outage-held.catalogOutcome' `
        -Condition ($null -ne $outage -and [string]$outage.catalogOutcome -eq 'error=provider_unavailable')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-outage-held.catalogProblemNamesProvider' `
        -Condition ($null -ne $outage -and [string]$outage.catalogProblem -match 'edge')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-outage-held.readinessHeld' `
        -Condition ($null -ne $outage -and [string]$outage.readinessText -eq 'The cast is ready.')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.refreshRan' `
        -Condition ($null -ne $restored -and [bool]$restored.refreshRan)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.catalogOutcome' `
        -Condition ($null -ne $restored -and [string]$restored.catalogOutcome -match '^voices=[1-9][0-9]*$')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.catalogProblemCleared' `
        -Condition ($null -ne $restored -and [string]::IsNullOrWhiteSpace([string]$restored.catalogProblem))
}

# CastingAutomatic: the engine's automatic pass over the fixture catalog on the v4 shell. The
# verdict observes the rendered "Randomize will fill N roles." sentence (no seam reads the
# announcement), the role rows' assignment marks and problems, the picker rows' select state, the
# rail, and the real process tree: the sentence's count agrees with the fills the press made, the
# pass fills the narrator and the unknown speaker as well as the characters, the blocked row stays
# unchosen with all three remedies named, the narrator takes an automatically held voice while the
# holder relocates still automatic, a recast opens the next round and changes the cast while the
# manual voice stays, and the pending round's plan reproduces on a second read. The pass results,
# the blocked text and remedies, the relocation, and the round rules belong to
# AutomaticCastingTests.Takeover, whose pass and repeat assertions own them.
function Invoke-CastingAutomaticVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'

    $running = Get-VerdictStep -Steps $workerSteps -Name 'worker-python-running'
    $review = Get-VerdictStep -Steps $workerSteps -Name 'review-rows'
    $gone = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-casting'
    $rail = Get-VerdictStep -Steps $workerSteps -Name 'rail'
    $castRoles = Get-VerdictStep -Steps $workerSteps -Name 'cast-roles'
    $catalogFresh = Get-VerdictStep -Steps $workerSteps -Name 'catalog-fresh'
    $count = Get-VerdictStep -Steps $workerSteps -Name 'count-before'
    $first = Get-VerdictStep -Steps $workerSteps -Name 'first-pass'
    $blocked = Get-VerdictStep -Steps $workerSteps -Name 'blocked-rows'
    $wide = Get-VerdictStep -Steps $workerSteps -Name 'wide-pool'
    $recastFirst = Get-VerdictStep -Steps $workerSteps -Name 'recast-first'
    $recastRepeat = Get-VerdictStep -Steps $workerSteps -Name 'recast-repeat'
    $workersGone = Get-VerdictStep -Steps $workerSteps -Name 'workers-gone'
    $windowClosed = Get-VerdictStep -Steps $workerSteps -Name 'window-closed'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.fixtureWorkerPresent' `
        -Condition ($null -ne $staging -and [bool]$staging.fixtureWorkerPresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.modeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.modeFilePresent)

    # The named analysis worker, not the background warm-up's: every process the step recorded is
    # the BookNLP worker, and it is gone before the first casting step.
    $runningWorkers = if ($null -ne $running) { @($running.workers) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'worker-python-running.marker' `
        -Condition ($runningWorkers.Count -ge 1 -and @($runningWorkers |
                Where-Object { ([string]$_).ToLowerInvariant().Contains('workers\booknlp\worker.py') }).Count -eq $runningWorkers.Count)
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-casting.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)

    $reviewNames = if ($null -ne $review) { @($review.names) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.names' `
        -Condition ($reviewNames.Count -ge 1 -and @($reviewNames | Where-Object { [string]::IsNullOrWhiteSpace([string]$_) }).Count -eq 0)

    # The rail moves the one window between screens, and the UIA tree shows only the marker of the
    # screen that is active.
    $railEntries = if ($null -ne $rail) { @($rail.entries) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'rail.entries' `
        -Condition ($railEntries.Count -eq 4)
    Add-VerdictFailure -Failed $Failed -Name 'rail.singleScreen' `
        -Condition ($railEntries.Count -eq 4 -and @($railEntries | Where-Object { @($_.otherScreenMarkers).Count -ne 0 }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'rail.castingMarker' `
        -Condition ($railEntries.Count -eq 4 -and [string]$railEntries[3].marker -eq 'CastingHeader')

    $characterRoleIds = if ($null -ne $castRoles) { @($castRoles.characterRoleIds) } else { @() }
    $characterNames = if ($null -ne $castRoles) { @($castRoles.characterNames) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.pairing' `
        -Condition ($characterRoleIds.Count -ge 1 -and $characterRoleIds.Count -eq $characterNames.Count)

    # The refresh is proven served by the fixture worker's own catalog log, and the default US+UK
    # pool is what the picker shows afterwards.
    $freshIds = if ($null -ne $catalogFresh) { @($catalogFresh.uiVoiceIds) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.served' `
        -Condition ($null -ne $catalogFresh -and [bool]$catalogFresh.refreshRan `
            -and [string]$catalogFresh.catalogOutcome -match '^voices=[1-9][0-9]*$')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.uiVoiceIds' `
        -Condition (@($freshIds | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 `
            -and @($freshIds | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural', 'xx-XX-NoGenderNeural' }).Count -eq 0)
    # The four fixed roles hold voices taken by hand before the first press: the narrator and
    # the unknown speaker from the fixture catalog, the reserved fallback pair from the staged
    # Phonon catalogue, two distinct voices.
    $narratorAssigned = Get-VerdictStep -Steps $workerSteps -Name 'narrator-assigned'
    $unknownAssigned = Get-VerdictStep -Steps $workerSteps -Name 'unknown-assigned'
    $fallbackAssigned = Get-VerdictStep -Steps $workerSteps -Name 'fallback-assigned'
    Add-VerdictFailure -Failed $Failed -Name 'narrator-assigned.assignment' `
        -Condition ($null -ne $narratorAssigned -and [string]$narratorAssigned.voiceId -eq 'en-US-AriaNeural' `
            -and -not [string]::IsNullOrWhiteSpace([string]$narratorAssigned.assignment))
    Add-VerdictFailure -Failed $Failed -Name 'unknown-assigned.assignment' `
        -Condition ($null -ne $unknownAssigned -and [string]$unknownAssigned.voiceId -eq 'en-GB-RyanNeural' `
            -and -not [string]::IsNullOrWhiteSpace([string]$unknownAssigned.assignment))
    Add-VerdictFailure -Failed $Failed -Name 'fallback-assigned.distinctVoices' `
        -Condition ($null -ne $fallbackAssigned -and [bool]$fallbackAssigned.distinctVoices `
            -and -not [string]::IsNullOrWhiteSpace([string]$fallbackAssigned.femaleAssignment) `
            -and -not [string]::IsNullOrWhiteSpace([string]$fallbackAssigned.maleAssignment))

    # The standing sentence is rendered by the live WPF surface and no seam reads it, so its
    # positive count and its agreement with the first pass's fills stay here.
    Add-VerdictFailure -Failed $Failed -Name 'count-before.fillCount' `
        -Condition ($null -ne $count -and [int]$count.fillCount -gt 0 `
            -and [string]$count.text -match '^Randomize will fill [1-9]\d* roles?\.$')
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.charactersAutomatic' `
        -Condition ($null -ne $first -and [int]$first.characterCount -gt 0 -and [bool]$first.charactersAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.staticsManual' `
        -Condition ($null -ne $first -and [bool]$first.staticsManual)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.noBlocked' `
        -Condition ($null -ne $first -and [bool]$first.noBlocked)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.countConsistent' `
        -Condition ($null -ne $first -and [bool]$first.countConsistent)

    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.nonEmpty' `
        -Condition ($null -ne $blocked -and [bool]$blocked.nonEmpty)
    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.namesCharacter' `
        -Condition ($null -ne $blocked -and [bool]$blocked.namesCharacter)
    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.remediesComplete' `
        -Condition ($null -ne $blocked -and [bool]$blocked.remediesComplete)
    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.rowNotChosen' `
        -Condition ($null -ne $blocked -and [bool]$blocked.rowNotChosen)
    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.rowHasProblem' `
        -Condition ($null -ne $blocked -and [bool]$blocked.rowHasProblem)

    # The restored wide pool fills every character automatically while the manual statics stay
    # put, with no block standing.
    Add-VerdictFailure -Failed $Failed -Name 'wide-pool.charactersAutomatic' `
        -Condition ($null -ne $wide -and [bool]$wide.charactersAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'wide-pool.staticsManual' `
        -Condition ($null -ne $wide -and [bool]$wide.staticsManual)
    Add-VerdictFailure -Failed $Failed -Name 'wide-pool.noUnassigned' `
        -Condition ($null -ne $wide -and [bool]$wide.noUnassigned)
    Add-VerdictFailure -Failed $Failed -Name 'wide-pool.noBlocked' `
        -Condition ($null -ne $wide -and [bool]$wide.noBlocked)

    # A press after the restore opens the next round: the cast changes, every static keeps its
    # hand-picked voice, and the sentence the press was offered with landed exactly its fills.
    Add-VerdictFailure -Failed $Failed -Name 'recast-first.castChanged' `
        -Condition ($null -ne $recastFirst -and [bool]$recastFirst.castChanged -and @($recastFirst.changedRoles).Count -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'recast-first.staticsKept' `
        -Condition ($null -ne $recastFirst -and [bool]$recastFirst.staticsKept)
    Add-VerdictFailure -Failed $Failed -Name 'recast-first.charactersAutomatic' `
        -Condition ($null -ne $recastFirst -and [bool]$recastFirst.charactersAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'recast-first.planReproduced' `
        -Condition ($null -ne $recastFirst -and [bool]$recastFirst.planReproduced)

    # Reading the screen never advances the round: the pending offer reproduces on a second read
    # and the applied cast holds still.
    Add-VerdictFailure -Failed $Failed -Name 'recast-repeat.countStable' `
        -Condition ($null -ne $recastRepeat -and [bool]$recastRepeat.countStable)
    Add-VerdictFailure -Failed $Failed -Name 'recast-repeat.reproducesAfterPress' `
        -Condition ($null -ne $recastRepeat -and [bool]$recastRepeat.reproducesAfterPress)
    Add-VerdictFailure -Failed $Failed -Name 'recast-repeat.vectorStable' `
        -Condition ($null -ne $recastRepeat -and [bool]$recastRepeat.vectorStable)
    Add-VerdictFailure -Failed $Failed -Name 'recast-repeat.castUnchanged' `
        -Condition ($null -ne $recastRepeat -and [bool]$recastRepeat.castUnchanged)

    Add-VerdictFailure -Failed $Failed -Name 'workers-gone.workerGone' `
        -Condition ($null -ne $workersGone -and [bool]$workersGone.workerGone)
    Add-VerdictFailure -Failed $Failed -Name 'window-closed.step' `
        -Condition ($null -ne $windowClosed)
}

