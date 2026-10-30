<#
.SYNOPSIS
    EdgePreview parent phase: the shared run lifecycle plus this scenario's live-service and
    playback observations.
#>

function Invoke-EdgePreviewParentFlow {
    param($smoke, $fixture)
    # No fixture worker is staged for this scenario; both paths are read before the helper
    # frees the copy, because their absence is the catalog observation.
    $edgeWorkerDir = Join-Path $fixture.AppDir 'workers/edge'
    $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
    $modeFilePresent = Test-Path (Join-Path $edgeWorkerDir 'smoke-mode.txt')

    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'EdgePreview'

    # Observations only; the pure verdict decides the scenario.
    $reportData = $run.Report
    $reportData['catalog'] = [ordered]@{
        mechanism                = 'the live Edge service; no fixture worker is staged in this scenario''s app copy'
        fixtureWorkerPresent     = $fixtureWorkerPresent
        modeFilePresent          = $modeFilePresent
        previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
    }
    $reportData['prerequisite'] = [ordered]@{
        policy = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
    }
    $reportData['playback'] = [ordered]@{
        pcmAudibility = 'device presence is recorded in the media-device step; audibility itself rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero); when no active render device is present the player must report a device failure and no audible claim is possible'
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
