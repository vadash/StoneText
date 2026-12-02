<#
.SYNOPSIS
    OnlineAnalysis: the Settings Test LLM probe, the Online source switch, an online analysis
    of the tiny dialogue over a local stub, its Review rows and GenderTag prefill, and the one
    FailedBlocks Activity warning.
#>

$null = Assert-SmokeFlowParts -Name 'OnlineAnalysis'

New-SmokeScenario -Name 'OnlineAnalysis' -OptIn -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'Online LLM pipeline over a local loopback stub: Test LLM probe, Online source switch, online Review rows with GenderTag prefill, and one FailedBlocks Activity warning (needs no live service).' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'OnlineAnalysis' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    return (Invoke-SmokeFlowPhase -Name 'OnlineAnalysis' -Phase ParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'OnlineAnalysis' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-OnlineAnalysisVerdict'

# Prepare.ps1     fixture staging: the app copy, the stub .env entry, the data root, the book
# ParentFlow.ps1  local stub lifecycle, app launch, worker job, and the evidence report
# WorkerFlow.ps1  probe, source switch, online analysis, Review rows, GenderTag, warning
