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
