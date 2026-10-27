<#
.SYNOPSIS
    CastingAutomatic parent phase: launch the app and the worker job on the scenario's
    ghost desktop, then turn the worker's evidence steps into the run report.
#>

function Invoke-CastingAutomaticParentFlow {
    param($smoke, $fixture)
    $appDir = $fixture.AppDir
    $dataRoot = $fixture.DataRoot
    $modeFile = $fixture.ModeFile
    $edgeWorkerDir = Join-Path $appDir 'workers/edge'

    # The app and the UIA driver share the scenario's per-run ghost win32 desktop:
    # no user focus or input can reach either, and the run cannot steal focus back.
    $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'casting-automatic'
            WorkingDirectory = $fixture.LaunchDir
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'CastingAutomatic'; ProcessId = $app.Pid; TimeoutSeconds = 540
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
                WorkerModeFile = $modeFile
            })
        $exitCode = $smoke.WaitExit($app, 30)

        $freshStep = Get-VerdictStep -Steps $job.steps -Name 'catalog-fresh'
        $rolesStep = Get-VerdictStep -Steps $job.steps -Name 'cast-roles'
        $reviewStep = Get-VerdictStep -Steps $job.steps -Name 'review-rows'
        $workerGoneStep = Get-VerdictStep -Steps $job.steps -Name 'worker-exited-before-casting'
        $countStep = Get-VerdictStep -Steps $job.steps -Name 'count-before'
        $firstPassStep = Get-VerdictStep -Steps $job.steps -Name 'first-pass'
        $blockedStep = Get-VerdictStep -Steps $job.steps -Name 'blocked-rows'
        $poolStep = Get-VerdictStep -Steps $job.steps -Name 'wide-pool'
        $takeoverStep = Get-VerdictStep -Steps $job.steps -Name 'takeover'
        $recast1Step = Get-VerdictStep -Steps $job.steps -Name 'recast-first'
        $recast2Step = Get-VerdictStep -Steps $job.steps -Name 'recast-repeat'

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
                modeControl          = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok)'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent      = $modeFilePresent
                sourceRevision       = 'fixture-edge-tts 1.0'
                uiVoiceIdsFresh      = $freshStep.uiVoiceIds
            }
            analysis         = [ordered]@{
                reviewRowNames   = $reviewStep.names
                characterRoleIds = $rolesStep.characterRoleIds
                characterNames   = $rolesStep.characterNames
                workerGone       = [bool]$workerGoneStep.workerGone
            }
            countBefore      = [ordered]@{
                text      = [string]$countStep.text
                fillCount = [int]$countStep.fillCount
            }
            firstPass        = [ordered]@{
                roles                   = $firstPassStep.roles
                blockedText             = [string]$firstPassStep.blockedText
                countText               = [string]$firstPassStep.countText
                filledCount             = [int]$firstPassStep.filledCount
                everyCharacterAutomatic = [bool]$firstPassStep.everyCharacterAutomatic
                specialRolesNotChosen   = [bool]$firstPassStep.specialRolesNotChosen
                countConsistent         = [bool]$firstPassStep.countConsistent
            }
            blocked          = [ordered]@{
                text                 = [string]$blockedStep.blockedText
                blockedRoleId        = [string]$blockedStep.blockedRoleId
                blockedCharacterName = [string]$blockedStep.blockedCharacterName
                nonEmpty             = [bool]$blockedStep.nonEmpty
                namesCharacter       = [bool]$blockedStep.namesCharacter
                remediesComplete     = [bool]$blockedStep.remediesComplete
                rowNotChosen         = [bool]$blockedStep.rowNotChosen
                rowHasProblem        = [bool]$blockedStep.rowHasProblem
            }
            widePool         = [ordered]@{
                uiVoiceIds  = $poolStep.uiVoiceIds
                roles       = $poolStep.roles
                blockedText = [string]$poolStep.blockedText
            }
            takeover         = [ordered]@{
                voiceId              = [string]$takeoverStep.voiceId
                narratorBefore       = [string]$takeoverStep.narratorBefore
                narratorAssignment   = [string]$takeoverStep.narratorAssignment
                holderRoleId         = [string]$takeoverStep.holderRoleId
                holderBefore         = [string]$takeoverStep.holderBefore
                holderAfter          = [string]$takeoverStep.holderAfter
                holderChanged        = [bool]$takeoverStep.holderChanged
                holderStillAutomatic = [bool]$takeoverStep.holderStillAutomatic
                othersKept           = [bool]$takeoverStep.othersKept
                pickerRowSelectable  = [bool]$takeoverStep.pickerRowSelectable
                rolesBefore          = $takeoverStep.rolesBefore
                rolesAfter           = $takeoverStep.rolesAfter
            }
            recast           = [ordered]@{
                narratorAssignment = [string]$recast1Step.narratorAssignment
                manualKept         = [bool]$recast1Step.manualKept
                allAutomatic       = [bool]$recast1Step.allAutomatic
                vector1            = [string]$recast1Step.vector
                vector2            = [string]$recast2Step.vector
                repeatIdentical    = [bool]$recast2Step.repeatIdentical
            }
            worker           = $job
            exitCode         = $exitCode
            isolation        = [ordered]@{
                ghostDesktop = $smoke.DesktopName
                mechanism    = 'the app and the UIA driver both start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
                screenshots  = 'captured by the driver from inside the ghost desktop; a headless desktop can yield black frames, so the JSON steps are the evidence of record'
            }
            orphanWorkerPids = @($orphanPids)
        }

        return @{ Steps = $steps; Report = $reportData }
    } finally {
        $smoke.StopApp($app)
        Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
