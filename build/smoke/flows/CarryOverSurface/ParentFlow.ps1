<#
.SYNOPSIS
    CarryOverSurface parent phase: the shared run lifecycle plus the staged substitutions this
    scenario's evidence must name.
#>

function Invoke-CarryOverSurfaceParentFlow {
    param($smoke, $fixture)
    # Staging presence is a fact of the run's data root, read before the worker starts.
    $sourcePath = Join-Path $fixture.DataRoot ('books/' + $fixture.SourceFileName)
    $sourcePresent = Test-Path -LiteralPath $sourcePath -PathType Leaf

    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'CarryOverSurface' `
        -WaitSeconds 30 -WorkerFields @{
        SourceFileName  = $fixture.SourceFileName
        ReplacementPath = $fixture.ReplacementPath
        CharacterCount  = 500
        LlmEnvFile      = $fixture.LlmEnvFile
    }

    # Observations only; the pure verdict decides the scenario.
    Add-EvidenceStep -Steps $run.Steps -Step @{ step = 'orphan-workers'; pids = @($run.OrphanPids) }
    $reportData = $run.Report
    $reportData['substitutions'] = [ordered]@{
        analysis              = 'deterministic fixture analysis worker tests/fixtures/workers/carry_over_analysis_worker.py staged over workers/booknlp/worker.py in this scenario''s app copy; the real BookNLP model was NOT exercised'
        catalog               = 'the fixture edge worker answers the voice catalog; the live Edge catalog was NOT exercised'
        sourceDocument        = "committed carry-over source tests/fixtures/metadata/$($fixture.SourceFileName) copied into <DATA>/books, not a document exported by an earlier run of the app"
        sourceDocumentPresent = $sourcePresent
        characterCount        = 500
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
