<#
.SYNOPSIS
    MixedProviders worker phase: the real offline analysis, the v4 shell driven through its rail,
    role list, picker rows, Randomize round and selected-role strip, the mixed-provider cast, the
    conversion that synthesizes through both, and the export only a live run can observe.
#>

function Invoke-MixedProvidersWorkerFlow {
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
        DataRoot           = [string]$job.DataRoot
        PhononManifestPath = Join-Path $worker.Repo 'build/phonon-manifest.json'
        BooknlpMarker      = 'workers\booknlp\worker.py'
    }
    Invoke-MixedWarmupSettles $state
    Invoke-MixedStaticsAssignManual $state
    Invoke-MixedRandomizeStatesPreference $state
    Invoke-MixedCharactersAssignMixed $state
    Invoke-MixedConvertSamplesChunks $state
    Invoke-MixedExportProvesAudio $state
}
