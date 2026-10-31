<#
.SYNOPSIS
    OmniVoiceSynthesis: one real CUDA zero-shot conversion served by the resident OmniVoice
    worker, proven by the conversion's frozen device and runtime revision, the committed native
    WAV chunks, and the same runtime's one-chunk measurement.
#>

$null = Assert-SmokeFlowParts -Name 'OmniVoiceSynthesis'

New-SmokeScenario -Name 'OmniVoiceSynthesis' -OptIn -TimeoutSeconds 900 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'OmniVoice CUDA synthesis: the GPU name, driver, and peak VRAM are recorded, the book is analyzed and cast to the provider''s designed voices, one resident worker serves every chunk, and the conversion commits native 24 kHz mono WAV chunks (needs a CUDA card and a published bundle).' `
    -Prepare {
    param($smoke)
    return (Invoke-SmokeFlowPhase -Name 'OmniVoiceSynthesis' -Phase Prepare -Smoke $smoke)
} `
    -ParentFlow {
    param($smoke, $fixture)
    return (Invoke-SmokeFlowPhase -Name 'OmniVoiceSynthesis' -Phase ParentFlow -Smoke $smoke -Fixture $fixture)
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'OmniVoiceSynthesis' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-OmniVoiceSynthesisVerdict' -Sample 'OmniVoiceSynthesis.json' `
    -Mutation @{ Step = 'gpu'; Field = 'driverVersion'; Value = ''; Criterion = 'gpu.driverVersion' }
