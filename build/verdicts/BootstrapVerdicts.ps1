<#
.SYNOPSIS
    Verdicts for the bootstrap desktop-smoke scenarios.

.DESCRIPTION
    Every function is a pure verdict: it reads the evidence document it is given, appends
    every failed criterion name to $Failed, and never throws on a missing step.
#>

# ConfigFailure: the app must show the configuration error (worker captured the dialog) and
# exit 1 without creating a work tree under the selected data root.
function Invoke-ConfigFailureVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $dataRoot = Get-VerdictStep -Steps $steps -Name 'data-root'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and [int]$exit.exitCode -eq 1)
    Add-VerdictFailure -Failed $Failed -Name 'data-root.workTreeCreated' `
        -Condition ($null -ne $dataRoot -and $null -ne $dataRoot.workTreeCreated -and
        -not [bool]$dataRoot.workTreeCreated)
}

# SecondCopy: the second copy is refused with exit 1 by the worker-observed dialog. The
# first copy's data lock and its continued aliveness belong to
# BootstrapProcessTests.Second_instance_is_refused_while_first_runs and are not restated here.
function Invoke-SecondCopyVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $second = Get-VerdictStep -Steps $steps -Name 'second-exit'
    $worker = Get-VerdictStep -Steps $steps -Name 'second-worker'

    Add-VerdictFailure -Failed $Failed -Name 'second-worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'second-exit.exitCode' `
        -Condition ($null -ne $second -and [int]$second.exitCode -eq 1)
}

# ImportInteraction: the real picker flow completed in the worker and the app exited cleanly.
function Invoke-ImportInteractionVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
}

# ThemeToggle: the first launch starts Dark and its toggle names Light; the switch writes Light
# to window.json; the second launch reads the saved mode and its toggle names Dark.
function Invoke-ThemeToggleVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $first = Get-VerdictStep -Steps $steps -Name 'first-toggle'
    $firstExit = Get-VerdictStep -Steps $steps -Name 'first-exit'
    $saved = Get-VerdictStep -Steps $steps -Name 'saved-theme'
    $second = Get-VerdictStep -Steps $steps -Name 'second-toggle'
    $secondExit = Get-VerdictStep -Steps $steps -Name 'second-exit'

    Add-VerdictFailure -Failed $Failed -Name 'first-toggle.name' `
        -Condition ($null -ne $first -and [string]$first.name -eq 'Switch to light mode')
    Add-VerdictFailure -Failed $Failed -Name 'first-exit.exitCode' `
        -Condition ($null -ne $firstExit -and $null -ne $firstExit.exitCode -and [int]$firstExit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'saved-theme.themeMode' `
        -Condition ($null -ne $saved -and [string]$saved.themeMode -eq 'light')
    Add-VerdictFailure -Failed $Failed -Name 'second-toggle.name' `
        -Condition ($null -ne $second -and [string]$second.name -eq 'Switch to dark mode')
    Add-VerdictFailure -Failed $Failed -Name 'second-exit.exitCode' `
        -Condition ($null -ne $secondExit -and $null -ne $secondExit.exitCode -and [int]$secondExit.exitCode -eq 0)
}
