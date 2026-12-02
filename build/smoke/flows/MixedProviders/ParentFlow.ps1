<#
.SYNOPSIS
    MixedProviders parent phase: the shared run lifecycle plus this scenario's catalog and
    network observations.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-MixedProvidersPrepare returned.
#>
function Invoke-MixedProvidersParentFlow {
    param($smoke, $fixture)
    # One statement each of the substitution and of the network mechanism, used by both the
    # evidence step and the report, so the two records of one run cannot describe it differently.
    $catalogMechanism = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service and a real service catalog were NOT exercised'
    $networkMechanism = 'the bundled BookNLP worker runs its production offline path (HF_HUB_OFFLINE=1) and the Edge side is the deterministic fixture worker; kernel network denial was not attempted, so this run proves no service was reached, not that the network was blocked'

    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'MixedProviders' -KeepAppDir `
        -WorkerFields @{ WorkerModeFile = $fixture.ModeFile }

    # Observations of the kept app copy and the run's control files; the pure verdict decides
    # the scenario.
    $edgeWorkerDir = Join-Path $fixture.AppDir 'workers/edge'
    $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
    $modeFilePresent = Test-Path $fixture.ModeFile
    $synthModeFile = Join-Path $edgeWorkerDir 'smoke-synth-mode.txt'
    Add-EvidenceStep -Steps $run.Steps -Step @{ step = 'orphan-workers'; pids = @($run.OrphanPids) }
    Add-EvidenceStep -Steps $run.Steps -Step ([ordered]@{
            step                 = 'catalog-staging'
            fixtureWorkerPresent = $fixtureWorkerPresent
            modeFilePresent      = $modeFilePresent
            mode                 = $(if ($modeFilePresent) { (Get-Content -LiteralPath $fixture.ModeFile -Raw).Trim() } else { '' })
            synthMode            = $(if (Test-Path -LiteralPath $synthModeFile) { (Get-Content -LiteralPath $synthModeFile -Raw).Trim() } else { '' })
            liveServiceExercised = $false
            mechanism            = $catalogMechanism
        })
    # The analysis runs the production offline path; kernel-enforced denial needs an
    # AppContainer launch this machine cannot perform, so no scenario attempts it and the
    # run records the block as unexercised instead of claiming it.
    Add-EvidenceStep -Steps $run.Steps -Step ([ordered]@{
            step      = 'network'
            exercised = $false
            mechanism = $networkMechanism
        })

    $reportData = $run.Report
    $reportData['catalog'] = [ordered]@{
        mechanism            = $catalogMechanism
        fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
        fixtureWorkerPresent = $fixtureWorkerPresent
        modeFilePresent      = $modeFilePresent
        liveServiceExercised = $false
    }
    $reportData['network'] = [ordered]@{
        exercised = $false
        mechanism = $networkMechanism
    }
    $reportData['analysis'] = [ordered]@{
        mechanism          = [string]$fixture.AnalysisSubstitution
        liveModelExercised = $false
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
