<#
.SYNOPSIS
    CastingManual parent phase: launch the app and the worker job on the scenario's
    ghost desktop, then turn the worker's evidence steps into the run report.
#>

function Invoke-CastingManualParentFlow {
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
        $outageStep = Get-VerdictStep -Steps $job.steps -Name 'catalog-outage-held'
        $restoredStep = Get-VerdictStep -Steps $job.steps -Name 'catalog-restored-held'
        $modalStep = Get-VerdictStep -Steps $job.steps -Name 'modal-assignment'
        $fallbackStep = Get-VerdictStep -Steps $job.steps -Name 'fallback-assigned'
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
            book             = $fixture.Book
            appPath          = $appDir
            release          = [ordered]@{
                stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
            }
            catalog          = [ordered]@{
                mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
                fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
                modeControl          = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok / catalog-outage)'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent      = $modeFilePresent
                sourceRevision       = 'fixture-edge-tts 1.0'
                uiVoiceIdsFresh      = $freshStep.uiVoiceIds
            }
            analysis         = [ordered]@{
                reviewRowsAfterAnalysis = [int]$mergedStep.rowsBefore
                rowsMergedAway          = ([int]$mergedStep.rowsBefore - [int]$mergedStep.rowsAfter)
                survivorRowId           = [string]$mergedStep.survivorId
                workerGone              = [bool]$workerGoneStep.workerGone
            }
            roles            = [ordered]@{
                roleRowIds              = $rolesStep.roleRowIds
                characterRowId          = [string]$rolesStep.characterRowId
                characterName           = [string]$rolesStep.characterName
                narratorAssignment      = [string]$narratorStep.assignment
                unknownAssignment       = [string]$unknownStep.assignment
                characterAssignment     = [string]$characterStep.assignment
                readinessBeforeAnalysis = [string]$readyBeforeStep.text
                readinessBeforeCatalog  = [string]$readyNoCatalogStep.text
            }
            preference       = [ordered]@{
                set      = [string]$preferenceStep.set
                readback = [string]$preferenceStep.readback
            }
            reservation      = [ordered]@{
                attemptedVoiceId             = [string]$reservationStep.state.voiceId
                ownerVoiceId                 = [string]$reservationStep.state.ownerVoiceId
                checkboxDisabled             = [bool]$reservationStep.state.checkboxDisabled
                toggleThrew                  = [bool]$reservationStep.state.toggleThrew
                toggleError                  = [string]$reservationStep.state.toggleError
                containerSelectAttempted     = [bool]$reservationStep.state.containerSelectAttempted
                attemptedStillUnchecked      = [bool]$reservationStep.state.attemptedStillUnchecked
                assignmentUnchanged          = [bool]$reservationStep.state.assignmentUnchanged
                attemptedUncheckedAfterRound = [bool]$cleanStep.attemptedUnchecked
                ownerCheckedAfterRoundTrip   = [bool]$cleanStep.ownerChecked
                attemptedStillDisabled       = [bool]$cleanStep.attemptedStillDisabled
            }
            filter           = [ordered]@{
                defaultOffered             = $freshStep.uiVoiceIds
                otherOnVoiceIds            = $otherOnStep.uiVoiceIds
                ukOffVoiceIds              = $ukOffStep.uiVoiceIds
                ukOffHidUnowned            = [bool]$ukOffStep.soniaHidden
                ukOffRyanKeptVisible       = [bool]$ukOffStep.ryanKeptVisible
                ukOffReadinessUnchanged    = [bool]$ukOffStep.readinessUnchanged
                ukOnRestored               = [bool]$ukOnStep.soniaRestored
                ukOnOwnChoiceStillChecked  = [bool]$ukOnStep.ownChoiceStillChecked
                otherOffVoiceIds           = $otherOffStep.uiVoiceIds
                otherOffOwnChoiceKept      = [bool]$otherOffStep.ownChoiceKept
                otherOffAssignmentRetained = [bool]$otherOffStep.assignmentRetained
                otherOffReadinessUnchanged = [bool]$otherOffStep.readinessUnchanged
            }
            modal            = [ordered]@{
                rowIds             = @($modalStep.rowIds)
                rowTexts           = @($modalStep.rowTexts)
                castCharacterRowId = [string]$modalStep.castCharacterRowId
                closed             = [bool]$modalStep.closed
                pickerTitleBefore  = [string]$modalStep.pickerTitleBefore
                pickerTitleAfter   = [string]$modalStep.pickerTitleAfter
            }
            fallbacks        = [ordered]@{
                femaleVoiceId    = [string]$fallbackStep.femaleVoiceId
                femaleAssignment = [string]$fallbackStep.femaleAssignment
                maleVoiceId      = [string]$fallbackStep.maleVoiceId
                maleAssignment   = [string]$fallbackStep.maleAssignment
            }
            readiness        = [ordered]@{
                beforeCatalog    = [string]$readyNoCatalogStep.text
                afterAssignments = [string]$firstReadyStep.readinessText
            }
            outage           = [ordered]@{
                refreshRan     = [bool]$outageStep.refreshRan
                catalogOutcome = [string]$outageStep.catalogOutcome
                readinessText  = [string]$outageStep.readinessText
                assignments    = $outageStep.assignments
                uiVoiceIds     = $outageStep.uiVoiceIds
            }
            recovery         = [ordered]@{
                refreshRan         = [bool]$restoredStep.refreshRan
                catalogOutcome     = [string]$restoredStep.catalogOutcome
                readinessText      = [string]$restoredStep.readinessText
                assignments        = $restoredStep.assignments
                uiVoiceIds         = $restoredStep.uiVoiceIds
                preferenceReadback = [string]$restoredStep.preferenceReadback
            }
            worker           = $job
            exitCode         = $exitCode
            orphanWorkerPids = @($orphanPids)
        }

        return @{ Steps = $steps; Report = $reportData }
    } finally {
        $smoke.StopApp($app)
        Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
