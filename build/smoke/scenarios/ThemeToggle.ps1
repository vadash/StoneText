<#
.SYNOPSIS
    ThemeToggle: the rail theme toggle's two-mode name and the saved mode surviving a restart.
#>

$null = Assert-SmokeFlowParts -Name 'ThemeToggle'

New-SmokeScenario -Name 'ThemeToggle' -TimeoutSeconds 90 `
    -WorkerFields @('ExpectedName', 'Toggle') `
    -Description 'Two launches on one empty data root: the rail toggle reads and switches Dark to Light, the saved mode returns Light at the next start, and both launches close cleanly.' `
    -Prepare {
    param($smoke)
    Invoke-SmokeFlowPhase -Name 'ThemeToggle' -Phase Prepare -Smoke $smoke
} `
    -ParentFlow {
    param($smoke, $fixture)
    Invoke-SmokeFlowPhase -Name 'ThemeToggle' -Phase ParentFlow -Smoke $smoke -Fixture $fixture
} `
    -WorkerFlow {
    param($worker)
    Invoke-SmokeFlowPhase -Name 'ThemeToggle' -Phase WorkerFlow -Worker $worker
} `
    -Verdict 'Invoke-ThemeToggleVerdict' -Sample 'ThemeToggle.json' `
    -Mutation @{ Step = 'second-toggle'; Field = 'name'; Value = 'Switch to light mode'; Criterion = 'second-toggle.name' }

# Prepare.ps1     one empty data root with no window.json
# ParentFlow.ps1  two launches and the saved-state read between them
# WorkerFlow.ps1  the ThemeToggle UIA name, the switch, and the WM_CLOSE close
