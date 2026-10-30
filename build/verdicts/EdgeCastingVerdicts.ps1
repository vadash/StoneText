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

# EdgePreview: the live Edge catalog, the synthesis cancellation seen against the real worker
# process tree, the committed preview file and its byte count, the machine's audio render device,
# and the reclaimed process tree. The live service and a render device are prerequisites: their
# absence is a failing criterion, never a silent pass. The cancellation's nothing-committed rule
# is EdgeCancellationTests'; the release of a previous preview file and the player's open, play,
# close and failure sentences are WaveOutPreviewPlayerTests' and WinmmWaveOutDeviceTests'; the MP3
# profile and the file's frame measurement are EdgeNativeAudioContractTests'.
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
    Add-VerdictFailure -Failed $Failed -Name 'media-device.renderDevicePresent' `
        -Condition ($null -ne $device -and [bool]$device.renderDevicePresent)

    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aWorkerSeen' `
        -Condition ($null -ne $cancel -and [bool]$cancel.aWorkerSeen)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.aWorkerExited' `
        -Condition ($null -ne $cancel -and [bool]$cancel.aWorkerExited)
    Add-VerdictFailure -Failed $Failed -Name 'cancel-preview.bCommitted' `
        -Condition ($null -ne $cancel -and [bool]$cancel.bCommitted)

    Add-VerdictFailure -Failed $Failed -Name 'release-previous-preview.newFileCommitted' `
        -Condition ($null -ne $release -and [bool]$release.newFileCommitted)
    Add-VerdictFailure -Failed $Failed -Name 'preview-b-playback.bytes' `
        -Condition ($null -ne $mp3 -and [long]$mp3.bytes -gt 0)

    Add-VerdictFailure -Failed $Failed -Name 'workers-gone.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)
}

# CastingManual: the fixture-staged manual casting flow. It observes only what a seam cannot see:
# the fixture staging, the real process tree and app exit, the modal the real WPF surface closed,
# the UIA-disabled reserved row, the rendered readiness verdict, the screen's catalog problem
# line that names a provider a partial refresh could not reach, and the fixture worker's own
# catalog log across an outage and a recovery. The seams own the rest: CastRolePickerTests owns
# the default US+UK pool, the accent filter, and the struck reserved row; CastStateTests owns
# partial readiness, manual provenance, the reservation, and the held catalog across a failed
# refresh; VoicePickerColumnsTests owns the modal's frozen row order, its retarget, and the
# per-column hiding; FallbackReadinessTests owns the gendered fallback voices;
# CastingWorkflowTests owns the refresh outage that keeps the last catalog visible.
function Invoke-CastingManualVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'

    $gone = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-casting'
    $modal = Get-VerdictStep -Steps $workerSteps -Name 'modal-assignment'
    $reservation = Get-VerdictStep -Steps $workerSteps -Name 'reservation-attempt'
    $firstReady = Get-VerdictStep -Steps $workerSteps -Name 'first-ready'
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

    Add-VerdictFailure -Failed $Failed -Name 'modal-assignment.closed' `
        -Condition ($null -ne $modal -and [bool]$modal.closed)
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-casting.workerGone' `
        -Condition ($null -ne $gone -and [bool]$gone.workerGone)

    # The fallback row reads crossed out and its select control UIA-disabled for another role.
    # The state that produces that rendering belongs to CastStateTests and CastRolePickerTests.
    $reservationState = if ($null -ne $reservation) { $reservation.state } else { $null }
    Add-VerdictFailure -Failed $Failed -Name 'reservation-attempt.state.checkboxDisabled' `
        -Condition ($null -ne $reservationState -and [bool]$reservationState.checkboxDisabled)

    Add-VerdictFailure -Failed $Failed -Name 'first-ready.readinessText' `
        -Condition ($null -ne $firstReady -and [string]$firstReady.readinessText -eq 'The cast is ready.')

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
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.refreshRan' `
        -Condition ($null -ne $restored -and [bool]$restored.refreshRan)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.catalogOutcome' `
        -Condition ($null -ne $restored -and [string]$restored.catalogOutcome -match '^voices=[1-9][0-9]*$')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-restored-held.catalogProblemCleared' `
        -Condition ($null -ne $restored -and [string]::IsNullOrWhiteSpace([string]$restored.catalogProblem))
}

# CastingAutomatic: the engine's automatic pass over the fixture catalog. The verdict observes the
# rendered "Auto cast will fill N characters." sentence (no seam reads the announcement), the UIA
# row and control state, and the real process tree: the announced count is positive and agrees
# with the fills the first pass made, the blocked row stays unchosen and shows a problem, the
# takeover row stays selectable, and the app and workers exit clean. The pass results, blocked
# text and remedies, the narrator's relocation, and the recast's determinism belong to
# AutomaticCastingTests.Takeover, whose pass and repeat assertions own them.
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

    # The standing sentence is rendered by the live WPF surface and no seam reads it, so its
    # positive count and its agreement with the first pass's fills stay here.
    Add-VerdictFailure -Failed $Failed -Name 'count-before.fillCount' `
        -Condition ($null -ne $count -and [int]$count.fillCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'first-pass.countConsistent' `
        -Condition ($null -ne $first -and [bool]$first.countConsistent)

    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.rowNotChosen' `
        -Condition ($null -ne $blocked -and [bool]$blocked.rowNotChosen)
    Add-VerdictFailure -Failed $Failed -Name 'blocked-rows.rowHasProblem' `
        -Condition ($null -ne $blocked -and [bool]$blocked.rowHasProblem)

    # The narrator takes an automatically held voice, and the row must stay selectable because
    # automatic holdings never reserve.
    Add-VerdictFailure -Failed $Failed -Name 'takeover.pickerRowSelectable' `
        -Condition ($null -ne $takeover -and [bool]$takeover.pickerRowSelectable)

    Add-VerdictFailure -Failed $Failed -Name 'workers-gone.workerGone' `
        -Condition ($null -ne $workersGone -and [bool]$workersGone.workerGone)
}

