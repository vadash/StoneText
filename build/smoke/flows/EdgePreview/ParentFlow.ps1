<#
.SYNOPSIS
    EdgePreview parent phase: launch the app and the worker job on the scenario's ghost
    desktop, then report the run facts this phase observed and the worker's steps as
    recorded.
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

        $edgeWorkerDir = Join-Path $appDir 'workers/edge'
        $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
        $modeFilePresent = Test-Path (Join-Path $edgeWorkerDir 'smoke-mode.txt')
        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

        # Observations only; the pure verdict decides the scenario.
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
        $reportData = [ordered]@{
            book             = $fixture.Book
            appPath          = $appDir
            release          = [ordered]@{
                stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
            }
            catalog          = [ordered]@{
                mechanism                = 'the live Edge service; no fixture worker is staged in this scenario''s app copy'
                fixtureWorkerPresent     = $fixtureWorkerPresent
                modeFilePresent          = $modeFilePresent
                previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
            }
            prerequisite     = [ordered]@{
                policy = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
            }
            worker           = $job
            exitCode         = $exitCode
            orphanWorkerPids = @($orphanPids)
            playback         = [ordered]@{
                pcmAudibility = 'device presence is recorded in the media-device step; audibility itself rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero); when no active render device is present the player must report a device failure and no audible claim is possible'
            }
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
