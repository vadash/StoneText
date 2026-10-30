<#
.SYNOPSIS
    CastingManual parent phase: the shared run lifecycle plus this scenario's staging and
    catalog observations.
#>

function Invoke-CastingManualParentFlow {
    param($smoke, $fixture)
    # Staging presence is a fact of the run's app copy, read before the helper frees the copy.
    $edgeWorkerDir = Join-Path $fixture.AppDir 'workers/edge'
    $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
    $modeFilePresent = Test-Path $fixture.ModeFile

    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'CastingManual' `
        -WaitSeconds 30 -WorkerFields @{ WorkerModeFile = $fixture.ModeFile }

    # Observations only; the pure verdict decides the scenario.
    Add-EvidenceStep -Steps $run.Steps -Step @{ step = 'orphan-workers'; pids = @($run.OrphanPids) }
    Add-EvidenceStep -Steps $run.Steps -Step @{
        step = 'catalog-staging'; fixtureWorkerPresent = $fixtureWorkerPresent; modeFilePresent = $modeFilePresent
    }
    $reportData = $run.Report
    $reportData['catalog'] = [ordered]@{
        mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service was NOT exercised'
        fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
        modeControl          = 'workers/edge/smoke-mode.txt read per one-shot worker spawn (catalog-ok / catalog-outage)'
        fixtureWorkerPresent = $fixtureWorkerPresent
        modeFilePresent      = $modeFilePresent
        sourceRevision       = 'fixture-edge-tts 1.0'
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
