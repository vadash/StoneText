<#
.SYNOPSIS
    CastingManual worker phase: the real offline analysis and the manual cast, driven through
    the CastingFlow phases in order.
#>

function Invoke-CastingManualWorkerFlow {
    param($worker)
    # Kept in scope on purpose: the shared desktop helpers read $driver from the caller
    # chain instead of taking it as a parameter.
    $driver = $worker.Driver
    $steps = $worker.Steps
    # Sibling of CastingAutomatic over the same hoisted helpers and fixture catalog. The ghost
    # desktop's frames are blank by design (docs/agents/smoke.md, Isolation), so the UIA reads
    # the phases record are this scenario's evidence of record and the flow takes no screenshots.
    $state = @{
        Job   = $worker.Job
        Steps = $steps
        Repo  = $worker.Repo
    }
    Invoke-CastingManualImportSettles $state
    Invoke-CastingManualCastTakesVoices $state
    Invoke-CastingManualFiltersNarrowTable $state
    Invoke-CastingManualOutageKeepsHeldCatalog $state
    Invoke-CastingManualRecoveryChangesNothing $state
    Invoke-CastingManualReplaceResetsWork $state
}
