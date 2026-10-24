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

# SecondCopy: the first copy keeps the data lock and stays running while the second copy is
# refused with exit 1 by the worker-observed dialog.
function Invoke-SecondCopyVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $lock = Get-VerdictStep -Steps $steps -Name 'data-lock'
    $first = Get-VerdictStep -Steps $steps -Name 'first-exit'
    $second = Get-VerdictStep -Steps $steps -Name 'second-exit'
    $worker = Get-VerdictStep -Steps $steps -Name 'second-worker'

    Add-VerdictFailure -Failed $Failed -Name 'second-worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'second-exit.exitCode' `
        -Condition ($null -ne $second -and [int]$second.exitCode -eq 1)
    Add-VerdictFailure -Failed $Failed -Name 'first-exit.exitCode' `
        -Condition ($null -ne $first -and $null -eq $first.exitCode)
    Add-VerdictFailure -Failed $Failed -Name 'data-lock.heldByFirst' `
        -Condition ($null -ne $lock -and [bool]$lock.heldByFirst)
}

# CrashRelease: the first copy holds the lock, a hard kill releases it, and a relaunch starts
# and re-acquires it.
function Invoke-CrashReleaseVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $before = Get-VerdictStep -Steps $steps -Name 'lock-before-crash'
    $after = Get-VerdictStep -Steps $steps -Name 'lock-after-crash'
    $relaunch = Get-VerdictStep -Steps $steps -Name 'relaunch-exit'
    $relaunchLock = Get-VerdictStep -Steps $steps -Name 'lock-after-relaunch'

    Add-VerdictFailure -Failed $Failed -Name 'lock-before-crash.held' `
        -Condition ($null -ne $before -and [bool]$before.held)
    Add-VerdictFailure -Failed $Failed -Name 'lock-after-crash.free' `
        -Condition ($null -ne $after -and [bool]$after.free)
    Add-VerdictFailure -Failed $Failed -Name 'relaunch-exit.exitCode' `
        -Condition ($null -ne $relaunch -and $null -eq $relaunch.exitCode)
    Add-VerdictFailure -Failed $Failed -Name 'lock-after-relaunch.held' `
        -Condition ($null -ne $relaunchLock -and [bool]$relaunchLock.held)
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

# ContainerProbe: every socket probe inside the AppContainer is denied and at least one probe
# outside it connects, so the denial is the container, not a broken probe.
function Invoke-ContainerProbeVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $inside = Get-VerdictStep -Steps $steps -Name 'inside-probe'
    $outside = Get-VerdictStep -Steps $steps -Name 'outside-probe'

    $insideProbes = @()
    if ($null -ne $inside) { $insideProbes = @($inside.probes) }
    $outsideProbes = @()
    if ($null -ne $outside) { $outsideProbes = @($outside.probes) }

    # At least one probe must have run inside: an empty probe list would deny nothing and
    # would otherwise prove the block vacuously.
    Add-VerdictFailure -Failed $Failed -Name 'inside-probe.probes' `
        -Condition ($null -ne $inside -and $insideProbes.Count -ge 1 -and (
            @($insideProbes | Where-Object { $null -eq $_ -or $_.connected }).Count -eq 0))
    Add-VerdictFailure -Failed $Failed -Name 'outside-probe.probes' `
        -Condition ($null -ne $outside -and (
            @($outsideProbes | Where-Object { $_.connected }).Count -ge 1))
}
