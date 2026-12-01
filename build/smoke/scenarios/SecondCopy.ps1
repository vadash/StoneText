<#
.SYNOPSIS
    SecondCopy: a second application copy is refused while the first holds the data lock.
#>

New-SmokeScenario -Name 'SecondCopy' -TimeoutSeconds 60 -WorkerFields @() `
    -Description 'A second app copy is refused while the first holds the data lock.' `
    -Prepare {
    param($smoke)
    $dataA = Join-Path $smoke.SmokeRoot 'data-second-copy-a'
    $dataB = Join-Path $smoke.SmokeRoot 'data-second-copy-b'
    New-Item -ItemType Directory -Force -Path $dataA, $dataB | Out-Null
    # Both copies launch from one staged app copy, never from the publish folder:
    # Start-StoneText rewrites the launched config.json in place, so running on the
    # publish folder would leave a scratch data_root in the shipping bundle. The
    # second "copy" stays a junction, now pointing at the staged copy instead.
    $appCopy = Join-Path $smoke.SmokeRoot 'second-copy-app'
    New-Item -ItemType Directory -Force -Path $appCopy | Out-Null
    $app2Dir = Join-Path $smoke.SmokeRoot 'app2'
    if (Test-Path $app2Dir) { Remove-Item -LiteralPath $app2Dir -Force }
    New-Item -ItemType Junction -Path $app2Dir -Target $appCopy | Out-Null
    return @{ DataA = $dataA; DataB = $dataB; AppCopy = $appCopy; App2Dir = $app2Dir }
    } `
    -ParentFlow {
    param($smoke, $fixture)
    $dataA = $fixture.DataA
    $dataB = $fixture.DataB
    New-Item -ItemType Directory -Force -Path $fixture.AppCopy | Out-Null
    Invoke-Robocopy -Name 'second copy app staging' `
        -Source $smoke.PublishDir -Destination $fixture.AppCopy `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    $first = $smoke.StartApp(@{
            AppDir = $fixture.AppCopy; DataRoot = $dataA; Tag = 'second-copy-first'
        })
    try {
        [void](Wait-UiaCondition -Driver $smoke.Driver -TimeoutSeconds 30 -Optional -PollMilliseconds 250 `
                -Description "the data lock under $dataA to be held by the first copy" `
                -Probe { Test-LockHeld $dataA } `
                -StateOf { param($value) if ($value) { 'lock held' } else { 'lock free' } })
        $lockHeldByFirst = Test-LockHeld $dataA
        $second = $smoke.StartApp(@{
                AppDir = $fixture.App2Dir; DataRoot = $dataB; Tag = 'second-copy-second'
            })
        try {
            $job = $smoke.InvokeWorker(@{
                    Scenario = 'SecondCopy'; ProcessId = $second.Pid; TimeoutSeconds = 60
                })
            $exitCode = $smoke.WaitExit($second, 20)
            $firstExitCode = $smoke.ExitCode($first)
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'data-lock'; heldByFirst = $lockHeldByFirst }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'first-exit'; exitCode = $firstExitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'second-exit'; exitCode = $exitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'second-worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
            return @{
                Steps  = $steps
                Report = [ordered]@{
                    lockHeldByFirst = $lockHeldByFirst
                    secondWorker    = $job
                    secondExitCode  = $exitCode
                    firstExitCode   = $firstExitCode
                }
            }
        } finally {
            $smoke.StopApp($second)
        }
    } finally {
        $smoke.StopApp($first)
    }
} `
    -WorkerFlow {
    param($worker)
    $window = Wait-UiaDialog -Driver $worker.Driver
    $text = $window.Current.Name
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'error-window-text'; text = $text })
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'second-copy-refusal'
    Invoke-OkButton $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'ok-clicked' })
} `
    -Verdict 'Invoke-SecondCopyVerdict' -Sample 'SecondCopy.json' `
    -Mutation @{ Step = 'second-exit'; Field = 'exitCode'; Value = 0; Criterion = 'second-exit.exitCode' }
