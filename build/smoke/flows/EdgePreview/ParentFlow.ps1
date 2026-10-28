<#
.SYNOPSIS
    EdgePreview parent phase: launch the app and the worker job on the scenario's ghost
    desktop, then turn the worker's evidence steps into the run report.
#>

function Invoke-EdgePreviewParentFlow {
    param($smoke, $fixture)
    $appDir = $fixture.AppDir
    $dataRoot = $fixture.DataRoot

    $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'edge-preview'
            WorkingDirectory = $fixture.LaunchDir
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'EdgePreview'; ProcessId = $app.Pid; TimeoutSeconds = 600
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
            })
        $exitCode = $smoke.WaitExit($app, 60)

        $catalogStep = Get-VerdictStep -Steps $job.steps -Name 'live-catalog'
        $deviceStep = Get-VerdictStep -Steps $job.steps -Name 'media-device'
        $cancelStep = Get-VerdictStep -Steps $job.steps -Name 'cancel-preview'
        $releaseStep = Get-VerdictStep -Steps $job.steps -Name 'release-previous-preview'
        $mp3PlaybackStep = Get-VerdictStep -Steps $job.steps -Name 'preview-b-playback'
        $winmmStep = Get-VerdictStep -Steps $job.steps -Name 'winmm-playback'
        $pcmStep = Get-VerdictStep -Steps $job.steps -Name 'pcm-playback'
        $formatStep = Get-VerdictStep -Steps $job.steps -Name 'format-probe'
        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

        $pcmAudibleSituation = if (-not [bool]$deviceStep.renderDevicePresent) {
            'no active render device present: the player must report a device failure and no audible claim is possible'
        } else {
            'render device present and the production device accepted a buffer; audibility itself rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero)'
        }

        # Observations only; the pure verdict decides the scenario.
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
        $reportData = [ordered]@{
            appPath          = $appDir
            book             = $fixture.Book
            worker           = $job
            exitCode         = $exitCode
            catalog          = [ordered]@{
                uiRowCount               = [int]$catalogStep.uiRowCount
                uiVoiceIds               = $catalogStep.uiVoiceIds
                workerVoiceCount         = [int]$catalogStep.workerVoiceCount
                workerAvailableCount     = [int]$catalogStep.workerAvailableCount
                sourceRevision           = [string]$catalogStep.sourceRevision
                staleNotice              = [string]$catalogStep.staleNotice
                previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
            }
            prerequisite     = [ordered]@{
                mediaDevicePresent = [bool]$deviceStep.renderDevicePresent
                policy             = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
            }
            cancel           = [ordered]@{
                voiceId                     = [string]$cancelStep.voiceId
                aWorkerPids                 = $cancelStep.aWorkerPids
                aWorkerSeen                 = [bool]$cancelStep.aWorkerSeen
                aWorkerExited               = [bool]$cancelStep.aWorkerExited
                aCommittedBeforeCancelClick = [bool]$cancelStep.aCommittedBeforeCancelClick
                aPartOrOutputLeft           = [bool]$cancelStep.aPartOrOutputLeft
                bVoiceId                    = [string]$cancelStep.bVoiceId
                bCommitted                  = [bool]$cancelStep.bCommitted
                filesWhenCancelQueued       = $cancelStep.filesWhenCancelQueued
                filesAfterBCancelSettled    = $cancelStep.filesAfterBCancelSettled
            }
            release          = [ordered]@{
                previousVoiceId     = [string]$releaseStep.previousVoiceId
                previousFilePresent = [bool]$releaseStep.previousFilePresent
                previousFileDeleted = [bool]$releaseStep.previousFileDeleted
                newVoiceId          = [string]$releaseStep.newVoiceId
                newFileCommitted    = [bool]$releaseStep.newFileCommitted
                filesAfter          = $releaseStep.filesAfter
            }
            playback         = [ordered]@{
                mp3   = [ordered]@{
                    voiceId = [string]$mp3PlaybackStep.voiceId
                    file    = [string]$mp3PlaybackStep.file
                    bytes   = [long]$mp3PlaybackStep.bytes
                }
                pcm   = [ordered]@{
                    deviceCount            = [int]$pcmStep.deviceCount
                    openedWithoutFailure   = [bool]$pcmStep.openedWithoutFailure
                    failureMessage         = [string]$pcmStep.failureMessage
                    copyReleasedAfterClose = [bool]$pcmStep.copyReleasedAfterClose
                    playerHost             = [string]$pcmStep.playerHost
                    decode                 = [string]$pcmStep.decode
                    audibleDeviceSituation = $pcmAudibleSituation
                }
                winmm = [ordered]@{
                    deviceCount    = [int]$winmmStep.deviceCount
                    bufferAccepted = [bool]$winmmStep.bufferAccepted
                    deviceFailure  = [string]$winmmStep.deviceFailure
                    deviceHost     = [string]$winmmStep.deviceHost
                }
            }
            format           = [ordered]@{
                method               = [string]$formatStep.method
                ffprobeStaged        = [bool]$formatStep.ffprobeStaged
                file                 = [string]$formatStep.file
                bytes                = [long]$formatStep.bytes
                frames               = [int]$formatStep.frames
                durationSeconds      = [double]$formatStep.durationSeconds
                arithmeticBitrateBps = [int]$formatStep.arithmeticBitrateBps
                headerBitrateBps     = [int]$formatStep.headerBitrateBps
                headerSampleRateHz   = [int]$formatStep.headerSampleRateHz
                headerChannelMode    = [string]$formatStep.headerChannelMode
                headerMpegVersion    = [string]$formatStep.headerMpegVersion
            }
            orphanWorkerPids = @($orphanPids)
        }

        return @{ Steps = $steps; Report = $reportData }
    } finally {
        $smoke.StopApp($app)
        # The staged copy is proof scaffolding (like the asset-apps variant copies);
        # the evidence is in the report, the worker JSON, and the screenshots. Free
        # the disk immediately.
        Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
