<#
.SYNOPSIS
    CudaSynthesis: a real Phonon synthesis on this machine's NVIDIA GPU, selected by
    phonon.device = cuda and proven by the device the conversion froze and the child it started.
#>

$null = Assert-SmokeFlowParts -Name 'CudaSynthesis'

New-SmokeScenario -Name 'CudaSynthesis' -OptIn -TimeoutSeconds 900 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'CUDA Phonon synthesis: the GPU name, driver, and compute capability are recorded, the book is analyzed and cast to staged voices, and the conversion freezes and reports the cuda device (needs an Ampere card, compute capability 8.0 or newer).' `
    -Prepare {
    param($smoke)
    return (Invoke-SmokeFlowPhase -Name 'CudaSynthesis' -Phase Prepare -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    return (Invoke-SmokeFlowPhase -Name 'CudaSynthesis' -Phase ParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'CudaSynthesis' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-CudaSynthesisVerdict' -Sample 'CudaSynthesis.json' `
    -Mutation @{ Step = 'gpu'; Field = 'capability'; Value = '7.5'; Criterion = 'gpu.capability' }
