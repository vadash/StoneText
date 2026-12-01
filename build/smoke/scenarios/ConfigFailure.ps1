<#
.SYNOPSIS
    ConfigFailure: invalid configuration is refused with the shipped error dialog.
#>

New-SmokeScenario -Name 'ConfigFailure' -TimeoutSeconds 60 -WorkerFields @() `
    -Description 'Invalid configuration is refused with the shipped error dialog and exit 1, no work tree.' `
    -Prepare {
    param($smoke)
    # The scenario launches from its own app copy, never from the publish folder:
    # Start-StoneText rewrites the launched config.json in place, so running on the
    # publish folder would leave a scratch data_root in the shipping bundle.
    $appDir = Join-Path $smoke.SmokeRoot 'config-failure-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-Robocopy -Name 'config failure app staging' `
        -Source $smoke.PublishDir -Destination $appDir `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-config-failure'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    return @{ AppDir = $appDir; DataRoot = $dataRoot }
    } `
    -ParentFlow {
    param($smoke, $fixture)
    # A relative data_root cannot name a folder. The shipped empty placeholder is the portable
    # default, so only a value the loader must refuse proves the dialog and the exit code. The
    # invalid config is in place before CreateProcess, so the app cannot start with a valid one.
    $app = $smoke.StartApp(@{
            AppDir = $fixture.AppDir; DataRoot = 'relative-data'; WorkingDirectory = $smoke.SmokeRoot
            Tag = 'config-failure'
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'ConfigFailure'; ProcessId = $app.Pid; TimeoutSeconds = 60
            })
        $exitCode = $smoke.WaitExit($app, 20)
        $workTreeCreated = Test-Path (Join-Path $fixture.DataRoot 'work')
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'data-root'; workTreeCreated = $workTreeCreated }
        return @{
            Steps  = $steps
            Report = [ordered]@{
                worker          = $job
                exitCode        = $exitCode
                stderr          = (Read-Log (Join-Path $smoke.EvidenceDirectory 'config-failure.stderr.log'))
                workTreeCreated = $workTreeCreated
            }
        }
    } finally {
        $smoke.StopApp($app)
    }
} `
    -WorkerFlow {
    param($worker)
    $window = Wait-UiaDialog -Driver $worker.Driver
    $text = $window.Current.Name
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'error-window-text'; text = $text })
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'config-failure-dialog'
    Invoke-OkButton $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'ok-clicked' })
} `
    -Verdict 'Invoke-ConfigFailureVerdict' -Sample 'ConfigFailure.json' `
    -Mutation @{ Step = 'app-exit'; Field = 'exitCode'; Value = 0; Criterion = 'app-exit.exitCode' }
