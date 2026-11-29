<#
.SYNOPSIS
    CarryOverSurface worker phase: the carry-over import, the real carry-over source picker, the
    pending review after analysis, offline semantic failure with unchanged local selection,
    explicit selection and application, Drop, Refresh and Reconfirm, the five step labels, the
    randomize preview measurement, and the import lock, all observed through UI Automation on the
    scenario's ghost desktop.
#>

function Invoke-CarryOverSurfaceWorkerFlow {
    param($worker)
    $job = $worker.Job
    # Kept in scope on purpose: the shared desktop helpers read $driver from the caller
    # chain instead of taking it as a parameter.
    $driver = $worker.Driver
    $steps = $worker.Steps
    # The ghost desktop's frames are blank by design (docs/agents/smoke.md, Isolation), so the
    # UIA reads below are this scenario's evidence of record and the flow takes no screenshots.
    $state = @{
        Job                = $job
        Steps              = $steps
        Repo               = $worker.Repo
        AppDir             = [string]$job.AppDir
        PhononManifestPath = Join-Path $worker.Repo 'build/phonon-manifest.json'
    }
    Invoke-CarryOverImportDropsBook $state
    Invoke-CarryOverSourceAttachesReport $state
    Invoke-CarryOverAnalyzeSwitchesReport $state
    Invoke-CarryOverPendingActions $state
    Invoke-CarryOverStepLabelsRead $state
    Invoke-CarryOverStaticsFillUnassigned $state
    Invoke-CarryOverImportLocks $state
    Invoke-CarryOverWindowCloses $state
}
