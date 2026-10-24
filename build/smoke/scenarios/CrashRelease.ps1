<#
.SYNOPSIS
    CrashRelease: a hard-killed copy releases the data lock and a relaunch re-acquires it.
#>

New-SmokeScenario -Name 'CrashRelease' -TimeoutSeconds 0 -WorkerFields @() `
    -Description 'A crashed copy releases the data lock and a relaunch re-acquires it.' `
    -Prepare {
        param($smoke)
        $dataRoot = Join-Path $smoke.SmokeRoot 'data-crash'
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        return @{ DataRoot = $dataRoot }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $dataRoot = $fixture.DataRoot
        $first = $smoke.StartApp(@{
            AppDir = $smoke.PublishDir; DataRoot = $dataRoot; Tag = 'crash-first'
        })
        $firstClosed = $false
        try {
            [void](Wait-UiaCondition -Driver $smoke.Driver -TimeoutSeconds 30 -Optional -PollMilliseconds 250 `
                -Description "the data lock under $dataRoot to be held by the first copy" `
                -Probe { Test-LockHeld $dataRoot } `
                -StateOf { param($value) if ($value) { 'lock held' } else { 'lock free' } })
            $lockHeld = Test-LockHeld $dataRoot
            $smoke.KillApp($first)
            $crashExitCode = Wait-UiaProcessClosed -Driver $smoke.Driver -TimeoutSeconds 15 -Optional `
                -ExitCodeProbe { $smoke.ExitCode($first) } `
                -Description "the crashed application process $($first.Pid) to exit"
            # Handle teardown is asynchronous; give the OS a moment to release file locks.
            $lockFreeAfterCrash = $null -ne (Wait-UiaCondition -Driver $smoke.Driver -TimeoutSeconds 5 -Optional -PollMilliseconds 250 `
                    -Description "the data lock under $dataRoot to be released after the crash" `
                    -Probe { -not (Test-LockHeld $dataRoot) } `
                    -StateOf { param($value) if ($value) { 'lock free' } else { 'lock held' } })
            $smoke.CloseApp($first)
            $firstClosed = $true

            $relaunched = $smoke.StartApp(@{
                AppDir = $smoke.PublishDir; DataRoot = $dataRoot; Tag = 'crash-relaunch'
            })
            try {
                Wait-UiaSettle -Driver $smoke.Driver -Milliseconds 5000 -Reason 'relaunch startup settle'
                $relaunchExitCode = $smoke.ExitCode($relaunched)
                $lockHeldAfterRelaunch = Test-LockHeld $dataRoot
            } finally {
                $smoke.StopApp($relaunched)
            }
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'lock-before-crash'; held = $lockHeld }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'crash'; exitCode = $crashExitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'lock-after-crash'; free = $lockFreeAfterCrash }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'relaunch-exit'; exitCode = $relaunchExitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'lock-after-relaunch'; held = $lockHeldAfterRelaunch }
            return @{
                Steps  = $steps
                Report = [ordered]@{
                    lockHeldBeforeCrash    = $lockHeld
                    crashExitCode          = $crashExitCode
                    lockFreeAfterCrash     = $lockFreeAfterCrash
                    relaunchExitCode       = $relaunchExitCode
                    lockHeldAfterRelaunch  = $lockHeldAfterRelaunch
                }
            }
        } finally {
            if (-not $firstClosed) { $smoke.StopApp($first) }
        }
    } `
    -Verdict 'CrashRelease'
