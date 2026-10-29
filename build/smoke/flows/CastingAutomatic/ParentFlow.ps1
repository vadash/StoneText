<#
.SYNOPSIS
    CastingAutomatic parent phase: launch the app and the worker job on the scenario's
    ghost desktop, then report the run facts this phase observed and the worker's steps
    as recorded.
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
