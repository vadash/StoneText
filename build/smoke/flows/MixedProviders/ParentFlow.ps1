<#
.SYNOPSIS
    MixedProviders parent phase: launch the app and the worker job on the scenario's ghost
    desktop, then turn the worker's evidence steps into the run report.
#>

<#
.SYNOPSIS
    Runs the MixedProviders parent flow and returns @{ Steps; Report }.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-MixedProvidersPrepare returned.
#>
function Invoke-MixedProvidersParentFlow {
    param($smoke, $fixture)
    $appDir = $fixture.AppDir
    $dataRoot = $fixture.DataRoot
    $modeFile = $fixture.ModeFile
    $edgeWorkerDir = Join-Path $appDir 'workers/edge'

    $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'mixed-providers'
            WorkingDirectory = $fixture.LaunchDir
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'MixedProviders'; ProcessId = $app.Pid; TimeoutSeconds = 540
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
                WorkerModeFile = $modeFile
            })
        $exitCode = $smoke.WaitExit($app, 60)

        $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
        $modeFilePresent = Test-Path $modeFile
        $synthModeFile = Join-Path $edgeWorkerDir 'smoke-synth-mode.txt'
        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

        # Observations only; the pure verdict decides the scenario.
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step                 = 'catalog-staging'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent      = $modeFilePresent
                mode                 = $(if ($modeFilePresent) { (Get-Content -LiteralPath $modeFile -Raw).Trim() } else { '' })
                synthMode            = $(if (Test-Path -LiteralPath $synthModeFile) { (Get-Content -LiteralPath $synthModeFile -Raw).Trim() } else { '' })
                liveServiceExercised = $false
                mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service and a real service catalog were NOT exercised'
            })
        # The analysis runs the production offline path; kernel-enforced denial needs an
        # AppContainer launch this machine cannot perform, so no scenario attempts it and the
        # run records the block as unexercised instead of claiming it.
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step      = 'network'
                exercised = $false
                mechanism = 'the bundled BookNLP worker runs its production offline path (HF_HUB_OFFLINE=1) and the Edge side is the deterministic fixture worker; kernel network denial was not attempted, so this run proves no service was reached, not that the network was blocked'
            })

        $reportData = [ordered]@{
            book             = $fixture.Book
            appPath          = $appDir
            release          = [ordered]@{
                stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
            }
            catalog          = [ordered]@{
                mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
                fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent      = $modeFilePresent
                liveServiceExercised = $false
            }
            network          = [ordered]@{
                exercised = $false
                mechanism = 'production offline analysis path plus the deterministic fixture Edge worker; kernel network denial was not attempted on this machine'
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
    }
}
