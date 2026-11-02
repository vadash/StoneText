<#
.SYNOPSIS
    EdgePreview parent phase: the shared run lifecycle plus this scenario's live-service and
    playback observations.
#>

function Invoke-EdgePreviewParentFlow {
    param($smoke, $fixture)
    # No fixture worker is staged for this scenario; both paths are read before the helper frees
    # the copy, because their absence is part of the live-catalog fact.
    $edgeWorkerDir = Join-Path $fixture.AppDir 'workers/edge'
    $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
    $modeFilePresent = Test-Path (Join-Path $edgeWorkerDir 'smoke-mode.txt')

    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'EdgePreview'

    # The worker's raw UIA catalog read and its media-device probe travel back in the job. The
    # record's live-catalog step is assembled here so the mutation and the acceptance record read
    # one top-level step, while the worker document keeps the read exactly as it happened.
    $catalogRead = $null
    $device = $null
    foreach ($step in @($run.Job.steps)) {
        if ([string]$step.step -eq 'catalog-read') { $catalogRead = $step }
        if ([string]$step.step -eq 'media-device') { $device = $step }
    }
    # Observations only; the pure verdict decides the scenario.
    Add-EvidenceStep -Steps $run.Steps -Step @{ step = 'orphan-workers'; pids = @($run.OrphanPids) }
    Add-EvidenceStep -Steps $run.Steps -Step ([ordered]@{
            step                 = 'live-catalog'
            mechanism            = 'the live Edge TTS service read by the window''s automatic startup refresh and, after the fresh import cleared the held catalog, by the screen''s one Refresh press; no fixture worker is staged in this scenario''s app copy'
            service              = 'speech.platform.bing.com through the bundled runtime/edge worker'
            uiRowCount           = $(if ($null -ne $catalogRead) { [int]$catalogRead.uiRowCount } else { 0 })
            uiVoiceIds           = $(if ($null -ne $catalogRead) { @($catalogRead.uiVoiceIds) } else { @() })
            sourceRevision       = $(if ($null -ne $catalogRead) { [string]$catalogRead.sourceRevision } else { '' })
            sourceRevisionSource = 'the staged runtime/edge interpreter''s edge-tts package metadata: the exact string the live worker reports as its catalog source revision, so no second catalog request is made'
            catalogProblem       = $(if ($null -ne $catalogRead) { [string]$catalogRead.catalogProblem } else { '' })
            readiness            = $(if ($null -ne $catalogRead) { [string]$catalogRead.readiness } else { '' })
            renderDevicePresent  = $(if ($null -ne $device) { [bool]$device.renderDevicePresent } else { $false })
            fixtureWorkerPresent = $fixtureWorkerPresent
            modeFilePresent      = $modeFilePresent
        })

    $reportData = $run.Report
    $reportData['catalog'] = [ordered]@{
        mechanism                = 'the live Edge service; no fixture worker is staged in this scenario''s app copy'
        fixtureWorker            = 'none'
        fixtureWorkerPresent     = $fixtureWorkerPresent
        modeFilePresent          = $modeFilePresent
        requests                 = 'two app-owned reads: the automatic startup read and one refresh after the fresh import cleared the held catalog; the scenario sends no worker-protocol probe and never loops the live service'
        routineRuns              = 'live Edge is once-and-done: this opt-in run is the recording, and the fixture worker covers routine casting runs'
        previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
    }
    $reportData['prerequisite'] = [ordered]@{
        policy      = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
        internet    = 'speech.platform.bing.com:443 must be reachable; the catalog row count and the preview miss prove the live service answered'
        audioDevice = 'a render device must be present; the media-device and winmm-playback probes record it'
    }
    $reportData['playback'] = [ordered]@{
        pcmAudibility = 'device presence is recorded in the media-device step; audibility itself rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero)'
        limits        = 'audio plays on the default render device; the preview speech is the live service''s own; one run recorded, not looped'
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
