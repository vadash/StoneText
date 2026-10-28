<#
.SYNOPSIS
    Verdicts for the Edge preview and the manual/automatic casting desktop-smoke scenarios.

.DESCRIPTION
    Every function is a pure verdict: it reads the evidence document it is given, appends
    every failed criterion name to $Failed, and never throws on a missing step.

    The parent records only observations: the nested worker document, the application exit
    code, the leftover worker pids, and the staged fixture-catalog presence booleans. Every
    criterion the old parent switch enforced is re-encoded here, so the smoke's PASS/FAIL
    and its process exit code come from this seam.
#>

# EdgePreview: live Edge catalog, real synthesis cancellation, the close-before-delete file
# release, the production player decoding the committed fixture through the bundled FFmpeg and
# playing it on the wave-output device, and the committed MP3's measured format. The live
# service and an audio render device are prerequisites: their absence is a failing criterion,
# never a silent pass.
function Invoke-EdgePreviewVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'

    $catalog = Get-VerdictStep -Steps $workerSteps -Name 'live-catalog'
    $device = Get-VerdictStep -Steps $workerSteps -Name 'media-device'
    $cancel = Get-VerdictStep -Steps $workerSteps -Name 'cancel-preview'
    $release = Get-VerdictStep -Steps $workerSteps -Name 'release-previous-preview'
    $mp3 = Get-VerdictStep -Steps $workerSteps -Name 'preview-b-playback'
    $winmm = Get-VerdictStep -Steps $workerSteps -Name 'winmm-playback'
    $pcm = Get-VerdictStep -Steps $workerSteps -Name 'pcm-playback'
    $format = Get-VerdictStep -Steps $workerSteps -Name 'format-probe'
    $gone = Get-VerdictStep -Steps $workerSteps -Name 'workers-gone'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'live-catalog.uiRowCount' `
        -Condition ($null -ne $catalog -and [int]$catalog.uiRowCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'live-catalog.workerVoiceCount' `
        -Condition ($null -ne $catalog -and [int]$catalog.workerVoiceCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'live-catalog.sourceRevision' `
        -Condition ($null -ne $catalog -and -not [string]::IsNullOrWhiteSpace([string]$catalog.sourceRevision))
    Add-VerdictFailure -Failed $Failed -Name 'live-catalog.staleNotice' `
        -Condition ($null -ne $catalog -and $null -ne $catalog.staleNotice -and [string]$catalog.staleNotice -eq '')
    Add-VerdictFailure -Failed $Failed -Name 'media-device.renderDevicePresent' `
        -Condition ($null -ne $device -and [bool]$device.renderDevicePresent)

    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aWorkerSeen' `
        -Condition ($null -ne $cancel -and [bool]$cancel.aWorkerSeen)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aWorkerExited' `
        -Condition ($null -ne $cancel -and [bool]$cancel.aWorkerExited)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aCommittedBeforeCancelClick' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.aCommittedBeforeCancelClick -and -not [bool]$cancel.aCommittedBeforeCancelClick)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aPartOrOutputLeft' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.aPartOrOutputLeft -and -not [bool]$cancel.aPartOrOutputLeft)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.bCommitted' `
        -Condition ($null -ne $cancel -and [bool]$cancel.bCommitted)

    Add-VerdictFailure -Failed $Failed -Name 'release-previous-preview.previousFilePresent' `
        -Condition ($null -ne $release -and [bool]$release.previousFilePresent)
    Add-VerdictFailure -Failed $Failed -Name 'release-previous-preview.previousFileDeleted' `
        -Condition ($null -ne $release -and [bool]$release.previousFileDeleted)
    Add-VerdictFailure -Failed $Failed -Name 'release-previous-preview.newFileCommitted' `
        -Condition ($null -ne $release -and [bool]$release.newFileCommitted)
    Add-VerdictFailure -Failed $Failed -Name 'preview-b-playback.bytes' `
        -Condition ($null -ne $mp3 -and [long]$mp3.bytes -gt 0)

    # The production device, driven directly with a known tone: its own answer about the machine.
    Add-VerdictFailure -Failed $Failed -Name 'winmm-playback.bufferAccepted' `
        -Condition ($null -ne $winmm -and [bool]$winmm.bufferAccepted)
    Add-VerdictFailure -Failed $Failed -Name 'winmm-playback.deviceFailure' `
        -Condition ($null -ne $winmm -and [string]$winmm.deviceFailure -eq '')
    # The production player over the committed fixture: no failure reported and the file freed.
    Add-VerdictFailure -Failed $Failed -Name 'pcm-playback.openedWithoutFailure' `
        -Condition ($null -ne $pcm -and [bool]$pcm.openedWithoutFailure)
    Add-VerdictFailure -Failed $Failed -Name 'pcm-playback.failureMessage' `
        -Condition ($null -ne $pcm -and [string]$pcm.failureMessage -eq '')
    Add-VerdictFailure -Failed $Failed -Name 'pcm-playback.copyReleasedAfterClose' `
        -Condition ($null -ne $pcm -and [bool]$pcm.copyReleasedAfterClose)

    Add-VerdictFailure -Failed $Failed -Name 'format-probe.frames' `
        -Condition ($null -ne $format -and [int]$format.frames -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'format-probe.headerSampleRateHz' `
        -Condition ($null -ne $format -and [int]$format.headerSampleRateHz -eq 24000)
    Add-VerdictFailure -Failed $Failed -Name 'format-probe.headerChannelMode' `
        -Condition ($null -ne $format -and [string]$format.headerChannelMode -eq 'mono')
    Add-VerdictFailure -Failed $Failed -Name 'format-probe.headerBitrateBps' `
        -Condition ($null -ne $format -and [int]$format.headerBitrateBps -eq 96000)
    Add-VerdictFailure -Failed $Failed -Name 'format-probe.arithmeticBitrateBps' `
        -Condition ($null -ne $format -and [int]$format.arithmeticBitrateBps -ge 94000 -and
        [int]$format.arithmeticBitrateBps -le 98000)

    Add-VerdictFailure -Failed $Failed -Name 'workers-gone.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)
}

# CastingManual: the fixture-staged manual casting flow. Catalog freshness, the analysis
# worker's exit before casting, the three role assignments, the casting preference, the
# reserved-voice refusal, accent-filter retention, and the outage/recovery path are all
# re-encoded from the worker's raw observations.
function Invoke-CastingManualVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'

    $fresh = Get-VerdictStep -Steps $workerSteps -Name 'catalog-fresh'
    $gone = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-casting'
    $narrator = Get-VerdictStep -Steps $workerSteps -Name 'narrator-assigned'
    $unknown = Get-VerdictStep -Steps $workerSteps -Name 'unknown-assigned'
    $character = Get-VerdictStep -Steps $workerSteps -Name 'character-assigned'
    $preference = Get-VerdictStep -Steps $workerSteps -Name 'character-preference'
    $reservation = Get-VerdictStep -Steps $workerSteps -Name 'reservation-attempt'
    $clean = Get-VerdictStep -Steps $workerSteps -Name 'reservation-clean-state'
    $otherOn = Get-VerdictStep -Steps $workerSteps -Name 'filter-other-on'
    $ukOff = Get-VerdictStep -Steps $workerSteps -Name 'filter-uk-off'
    $ukOn = Get-VerdictStep -Steps $workerSteps -Name 'filter-uk-on'
    $otherOff = Get-VerdictStep -Steps $workerSteps -Name 'filter-other-off'
    $beforeCatalog = Get-VerdictStep -Steps $workerSteps -Name 'readiness-before-catalog'
    $firstReady = Get-VerdictStep -Steps $workerSteps -Name 'first-ready'
    $outage = Get-VerdictStep -Steps $workerSteps -Name 'stale-outage'
    $restored = Get-VerdictStep -Steps $workerSteps -Name 'restored-ready'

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

    Add-VerdictFailure -Failed $Failed -Name 'catalog-fresh.staleNotice' `
        -Condition ($null -ne $fresh -and $null -ne $fresh.staleNotice -and [string]$fresh.staleNotice -eq '')
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-casting.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)

    Add-VerdictFailure -Failed $Failed -Name 'narrator-assigned.assignment' `
        -Condition ($null -ne $narrator -and [string]$narrator.assignment -eq 'en-US-AriaNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'unknown-assigned.assignment' `
        -Condition ($null -ne $unknown -and [string]$unknown.assignment -eq 'en-GB-RyanNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'character-assigned.assignment' `
        -Condition ($null -ne $character -and [string]$character.assignment -eq 'en-AU-NatashaNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'character-preference.readback' `
        -Condition ($null -ne $preference -and $null -ne $preference.readback -and $null -ne $preference.set -and
        [string]$preference.readback -eq [string]$preference.set)

    # Reserved-voice refusal: disabled control, refused selection, unchanged assignment, and
    # the clean per-role view after a role round-trip.
    $reservationState = if ($null -ne $reservation) { $reservation.state } else { $null }
    Add-VerdictFailure -Failed $Failed -Name 'reservation-attempt.state.checkboxDisabled' `
        -Condition ($null -ne $reservationState -and [bool]$reservationState.checkboxDisabled)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-attempt.state.assignmentUnchanged' `
        -Condition ($null -ne $reservationState -and [bool]$reservationState.assignmentUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-clean-state.ariaUnchecked' `
        -Condition ($null -ne $clean -and [bool]$clean.ariaUnchecked)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-clean-state.ryanChecked' `
        -Condition ($null -ne $clean -and [bool]$clean.ryanChecked)
    Add-VerdictFailure -Failed $Failed -Name 'reservation-clean-state.ariaStillDisabled' `
        -Condition ($null -ne $clean -and [bool]$clean.ariaStillDisabled)

    # Accent filters: broadening reveals the Other pool; narrowing hides only unowned rows,
    # keeps reserved voices visible-but-unselectable, and leaves readiness untouched; the
    # out-of-filter saved choice stays selected and counted.
    Add-VerdictFailure -Failed $Failed -Name 'filter-other-on.uiVoiceIds' `
        -Condition ($null -ne $otherOn -and (@($otherOn.uiVoiceIds) -contains 'en-AU-NatashaNeural'))
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.soniaHidden' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.soniaHidden)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.ryanKeptVisible' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.ryanKeptVisible)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.ariaKeptVisible' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.ariaKeptVisible)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.ryanUnselectable' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.ryanUnselectable)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.ariaUnselectable' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.ariaUnselectable)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-off.readinessUnchanged' `
        -Condition ($null -ne $ukOff -and [bool]$ukOff.readinessUnchanged)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-on.soniaRestored' `
        -Condition ($null -ne $ukOn -and [bool]$ukOn.soniaRestored)
    Add-VerdictFailure -Failed $Failed -Name 'filter-uk-on.ownChoiceStillChecked' `
        -Condition ($null -ne $ukOn -and [bool]$ukOn.ownChoiceStillChecked)
    Add-VerdictFailure -Failed $Failed -Name 'filter-other-off.ownChoiceKept' `
        -Condition ($null -ne $otherOff -and [bool]$otherOff.ownChoiceKept)
    Add-VerdictFailure -Failed $Failed -Name 'filter-other-off.assignmentRetained' `
        -Condition ($null -ne $otherOff -and [bool]$otherOff.assignmentRetained)
    Add-VerdictFailure -Failed $Failed -Name 'filter-other-off.readinessUnchanged' `
        -Condition ($null -ne $otherOff -and [bool]$otherOff.readinessUnchanged)

    # Readiness: blocked before a catalog and before the cast is complete, ready afterwards.
    Add-VerdictFailure -Failed $Failed -Name 'readiness-before-catalog.text' `
        -Condition ($null -ne $beforeCatalog -and ([string]$beforeCatalog.text -like 'Not ready:*'))
    Add-VerdictFailure -Failed $Failed -Name 'first-ready.readinessText' `
        -Condition ($null -ne $firstReady -and [string]$firstReady.readinessText -eq 'The cast is ready.')

    # Outage keeps the stale-marked catalog, blocks readiness, and retains every assignment,
    # reservation, and row; recovery clears the notice and restores the saved preference.
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.staleNotice' `
        -Condition ($null -ne $outage -and ([string]$outage.staleNotice).Length -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.readinessText' `
        -Condition ($null -ne $outage -and ([string]$outage.readinessText -like 'Not ready:*'))
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.assignments.narrator' `
        -Condition ($null -ne $outage -and $null -ne $outage.assignments -and
        [string]$outage.assignments.narrator -eq 'en-US-AriaNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.assignments.unknown' `
        -Condition ($null -ne $outage -and $null -ne $outage.assignments -and
        [string]$outage.assignments.unknown -eq 'en-GB-RyanNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.assignments.character' `
        -Condition ($null -ne $outage -and $null -ne $outage.assignments -and
        [string]$outage.assignments.character -eq 'en-AU-NatashaNeural (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.reservedStillBlocked' `
        -Condition ($null -ne $outage -and [bool]$outage.reservedStillBlocked)
    $outageIds = if ($null -ne $outage) { @($outage.uiVoiceIds) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'stale-outage.uiVoiceIds' `
        -Condition (($outageIds -contains 'en-US-AriaNeural') -and ($outageIds -contains 'en-GB-RyanNeural') -and
        ($outageIds -contains 'en-AU-NatashaNeural'))
    Add-VerdictFailure -Failed $Failed -Name 'restored-ready.staleNotice' `
        -Condition ($null -ne $restored -and $null -ne $restored.staleNotice -and [string]$restored.staleNotice -eq '')
    Add-VerdictFailure -Failed $Failed -Name 'restored-ready.readinessText' `
        -Condition ($null -ne $restored -and [string]$restored.readinessText -eq 'The cast is ready.')
    Add-VerdictFailure -Failed $Failed -Name 'restored-ready.preferenceReadback' `
        -Condition ($null -ne $restored -and [string]$restored.preferenceReadback -eq 'Female')
}

# CastingAutomatic: the engine's automatic pass over the fixture catalog. The standing fill
# count must be positive, the first pass fully automatic with both special roles untouched and
# no block, the blocked pass must name the character and all three remedies, the narrator
# takeover moves the holder while every other row keeps its voice, and a recast repeats
# identically while manual choices stay fixed.
function Invoke-CastingAutomaticVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'

    $gone = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-casting'
    $count = Get-VerdictStep -Steps $workerSteps -Name 'count-before'
    $first = Get-VerdictStep -Steps $workerSteps -Name 'first-pass'
    $blocked = Get-VerdictStep -Steps $workerSteps -Name 'blocked-rows'
    $takeover = Get-VerdictStep -Steps $workerSteps -Name 'takeover'
    $recast1 = Get-VerdictStep -Steps $workerSteps -Name 'recast-first'
    $recast2 = Get-VerdictStep -Steps $workerSteps -Name 'recast-repeat'
    $workersGone = Get-VerdictStep -Steps $workerSteps -Name 'workers-gone'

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
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-casting.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)

    Add-VerdictFailure -Failed $Failed -Name 'count-before.fillCount' `
        -Condition ($null -ne $count -and [int]$count.fillCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.everyCharacterAutomatic' `
        -Condition ($null -ne $first -and [bool]$first.everyCharacterAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.specialRolesNotChosen' `
        -Condition ($null -ne $first -and [bool]$first.specialRolesNotChosen)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.countConsistent' `
        -Condition ($null -ne $first -and [bool]$first.countConsistent)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.blockedText' `
        -Condition ($null -ne $first -and $null -ne $first.blockedText -and [string]$first.blockedText -eq '')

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

    # The narrator takes an automatically held voice; the assignment must name that exact
    # voice and the row must stay selectable (automatic holdings never reserve).
    Add-VerdictFailure -Failed $Failed -Name 'takeover.narratorAssignment' `
        -Condition ($null -ne $takeover -and
        [string]$takeover.narratorAssignment -eq (([string]$takeover.voiceId) + ' (edge)'))
    Add-VerdictFailure -Failed $Failed -Name 'takeover.pickerRowSelectable' `
        -Condition ($null -ne $takeover -and [bool]$takeover.pickerRowSelectable)
    Add-VerdictFailure -Failed $Failed -Name 'takeover.holderChanged' `
        -Condition ($null -ne $takeover -and [bool]$takeover.holderChanged)
    Add-VerdictFailure -Failed $Failed -Name 'takeover.holderStillAutomatic' `
        -Condition ($null -ne $takeover -and [bool]$takeover.holderStillAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'takeover.othersKept' `
        -Condition ($null -ne $takeover -and [bool]$takeover.othersKept)

    Add-VerdictFailure -Failed $Failed -Name 'recast-first.manualKept' `
        -Condition ($null -ne $recast1 -and [bool]$recast1.manualKept)
    Add-VerdictFailure -Failed $Failed -Name 'recast-first.allAutomatic' `
        -Condition ($null -ne $recast1 -and [bool]$recast1.allAutomatic)
    Add-VerdictFailure -Failed $Failed -Name 'recast-repeat.repeatIdentical' `
        -Condition ($null -ne $recast2 -and [bool]$recast2.repeatIdentical)
    Add-VerdictFailure -Failed $Failed -Name 'workers-gone.workerGone' `
        -Condition ($null -ne $workersGone -and [bool]$workersGone.workerGone)
}

