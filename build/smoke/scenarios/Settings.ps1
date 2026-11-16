<#
.SYNOPSIS
    Settings: the rail Settings screen seeds from config.json, saves an edit, and names the restart.
#>

$null = Assert-SmokeFlowParts -Name 'Settings'

New-SmokeScenario -Name 'Settings' -TimeoutSeconds 90 `
    -Description 'One launch on an empty data root: the rail Settings screen seeds Edge sockets from config.json, saves 3, names the restart, the Preview button is present and enabled, and the rewritten config.json holds 3 after a clean exit.' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'Settings' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'Settings' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'Settings' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-SettingsVerdict' -Sample 'Settings.json' `
    -Mutation @{ Step = 'restart-note'; Field = 'text'; Value = 'Saved.'; Criterion = 'restart-note.text' }

# Prepare.ps1     one empty data root
# ParentFlow.ps1  one launch, then the rewritten config.json and the exit code after close
# WorkerFlow.ps1  the rail Settings entry, the seeded and edited Edge sockets, the save, the restart line, the Preview button presence, and the close
