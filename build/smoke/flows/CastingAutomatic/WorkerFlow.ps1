<#
.SYNOPSIS
    CastingAutomatic worker phase: the real offline analysis, the engine's automatic pass over the
    fixture Edge catalog, the blocked pass with its remedies, narrator takeover of an automatically
    held voice, and the recast round, all observed through UI Automation on the scenario's ghost
    desktop.
#>

function Invoke-CastingAutomaticWorkerFlow {
    param($worker)
    $job = $worker.Job
    # Kept in scope on purpose: the shared desktop helpers read $driver from the caller
    # chain instead of taking it as a parameter.
    $driver = $worker.Driver
    $steps = $worker.Steps
    # Sibling of CastingManual over the same hoisted helpers and fixture catalog. The ghost
    # desktop's frames are blank by design (docs/agents/smoke.md, Isolation), so the UIA reads
    # below are this scenario's evidence of record and the flow takes no screenshots.
    $state = @{
        Job                = $job
        Steps              = $steps
        Repo               = $worker.Repo
        AppDir             = [string]$job.AppDir
        PhononManifestPath = Join-Path $worker.Repo 'build/phonon-manifest.json'
        BooknlpMarker      = 'workers\booknlp\worker.py'
    }
    Invoke-CastingWarmupSettles $state
    Invoke-CastingAssignStaticsManual $state
    Invoke-CastingRandomizeFillsUnassigned $state
    Invoke-CastingBlockedPass $state
    Invoke-CastingWidePool $state
    Invoke-CastingRecastPreservesManual $state
}
