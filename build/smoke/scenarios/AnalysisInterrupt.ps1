<#
.SYNOPSIS
    AnalysisInterrupt: cancel, kill, and shutdown during analysis leave no orphan workers.
#>

New-SmokeScenario -Name 'AnalysisInterrupt' -TimeoutSeconds 900 `
    -WorkerFields @('Phase', 'AppDir') `
    -Description 'Cancel, kill, and shutdown paths for a running analysis leave no orphan workers.' `
    -Prepare {
        param($smoke)
        $appDir = Join-Path $smoke.SmokeRoot 'analysis-app\St one Tëxt Böök Äpp'
        if (-not (Test-Path (Join-Path $appDir 'StoneText.exe'))) {
            throw 'AnalysisInterrupt needs the relocated app from the BookAnalysis scenario (or run BookAnalysis first).'
        }
        # One file per folder: the picker view is virtualized, so the fixture must be the
        # visible item where the dialog opens (the app's working directory).
        $fixtureDir = Join-Path $smoke.SmokeRoot 'fixture-import'
        New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
        $null = Install-FixtureBook -Name 'fixture.epub' -DestinationDir $fixtureDir
        return @{ AppDir = $appDir; FixtureDir = $fixtureDir }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $results = [ordered]@{}
        $evidenceSteps = New-EvidenceStepList
        foreach ($phase in @('cancel', 'kill', 'shutdown')) {
            $dataRoot = Join-Path $smoke.SmokeRoot ("analysis-data-interrupt-" + $phase)
            if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
            New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

            $app = $smoke.StartApp(@{
                AppDir = $appDir; DataRoot = $dataRoot; Tag = "interrupt-$phase"
                WorkingDirectory = $fixture.FixtureDir
            })
            try {
                $job = $smoke.InvokeWorker(@{
                    Scenario = 'AnalysisInterrupt'; ProcessId = $app.Pid; TimeoutSeconds = 900
                    Phase = $phase; AppDir = $appDir
                })
                $workerObserved = Get-VerdictStep -Steps $job.steps -Name 'worker-python-running'
                $beforePids = @()
                if ($null -ne $workerObserved) {
                    $beforePids = @($workerObserved.workers | ForEach-Object { [int]($_ -replace ':.*', '') })
                }
                $workerRecord = @{ ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
                if ($phase -eq 'kill') {
                    # Hard kill with a live model run: kill-on-close must reap the worker
                    # and no late result may ever appear. The kill must hit a live app: an
                    # app that died on its own lets job-close reap the worker trivially,
                    # which is an app defect, so the raw exit code is recorded and the
                    # verdict fails it. Kill goes through the retained process handle;
                    # re-resolving the pid here races the exit and throws.
                    $beforeKillExitCode = $smoke.ExitCode($app)
                    $killIssued = $null -eq $beforeKillExitCode
                    if ($killIssued) { [StoneTextSmoke.Launcher]::Kill($app.Handle) }
                    [void](Wait-UiaProcessClosed -Driver $smoke.Driver -TimeoutSeconds 20 -Optional `
                        -ExitCodeProbe { $smoke.ExitCode($app) } `
                        -Description "the killed application process $($app.Pid) to exit")
                    $postKillExitCode = $smoke.ExitCode($app)
                    [void](Wait-UiaCondition -Driver $smoke.Driver -TimeoutSeconds 15 -Optional -PollMilliseconds 250 `
                        -Description "the worker processes $($beforePids -join ', ') to be reaped" `
                        -Probe { @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }).Count -eq 0 } `
                        -StateOf { param($value) if ($value) { 'workers reaped' } else { 'workers still alive' } })
                    $lateOutput = $null -ne (Wait-UiaCondition -Driver $smoke.Driver -TimeoutSeconds 10 -Optional -PollMilliseconds 500 `
                        -Description 'a late analysis result to appear after the kill' `
                        -Probe { @(Get-ChildItem (Join-Path $dataRoot 'work') -Recurse -Filter 'result.json' -ErrorAction SilentlyContinue).Count -gt 0 } `
                        -StateOf { param($value) if ($value) { 'late result appeared' } else { 'no late result' } })
                    $orphanProcesses = @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                    $orphanPids = @($orphanProcesses | ForEach-Object { [int]$_.Id })
                    $results[$phase] = [ordered]@{
                        worker = $job
                        appPid = $app.Pid
                        workerPids = $beforePids
                        beforeKillExitCode = $beforeKillExitCode
                        killIssued = $killIssued
                        postKillExitCode = $postKillExitCode
                        orphanPids = $orphanPids
                        lateResultSeen = [bool]$lateOutput
                    }
                    Add-EvidenceStep -Steps $evidenceSteps -Step @{
                        step = 'kill'; appPid = $app.Pid; workerPids = $beforePids; worker = $workerRecord
                        beforeKillExitCode = $beforeKillExitCode; killIssued = $killIssued
                        postKillExitCode = $postKillExitCode; orphanPids = $orphanPids
                        lateResultSeen = [bool]$lateOutput
                    }
                } else {
                    $timeoutSeconds = if ($phase -eq 'shutdown') { 150 } else { 30 }
                    $exitCode = $smoke.WaitExit($app, $timeoutSeconds)
                    $orphanProcesses = @($beforePids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
                    $orphanPids = @($orphanProcesses | ForEach-Object { [int]$_.Id })
                    $committed = @(Get-ChildItem (Join-Path $dataRoot 'work') -Recurse -Filter 'result.json' -ErrorAction SilentlyContinue |
                        ForEach-Object { $_.FullName })
                    # Cancel is one of the attempt-consuming outcomes: with a live worker
                    # cancelled, Analyze must read gated until a fresh import. Shutdown
                    # drains the analysis without recording a settled step.
                    $analyzeGated = $false
                    if ($phase -eq 'cancel') {
                        $settled = Get-VerdictStep -Steps $job.steps -Name 'settled'
                        if ($null -ne $settled) { $analyzeGated = [bool]$settled.analyzeGated }
                    }
                    $results[$phase] = [ordered]@{
                        worker = $job
                        appPid = $app.Pid
                        workerPids = $beforePids
                        exitCode = $exitCode
                        orphanPids = $orphanPids
                        committedResults = $committed
                        analyzeGated = $analyzeGated
                    }
                    Add-EvidenceStep -Steps $evidenceSteps -Step @{
                        step = $phase; appPid = $app.Pid; workerPids = $beforePids; worker = $workerRecord
                        exitCode = $exitCode; orphanPids = $orphanPids
                        committedResults = $committed; analyzeGated = $analyzeGated
                    }
                }
            } finally {
                $smoke.StopApp($app)
            }
        }
        return @{ Steps = $evidenceSteps; Report = $results }
    } `
    -WorkerFlow {
        param($worker)
        $window = Get-MainWindow
        Import-EpubThroughPicker $window 'fixture'
        Invoke-AppButton $window 'AnalyzeButton'
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-clicked' })

        $workers = Wait-WorkerPythonAlive
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-python-running'; workers = $workers })

        switch ($worker.Job.Phase) {
            'cancel' {
                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$window.Current.NativeWindowHandle)) 'CancelAnalysisButton'
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'cancel-clicked' })
                $dialogState = @{ hwnd = [IntPtr]::Zero; lines = @() }
                $cancelHwnd = Wait-UiaCondition -Driver $worker.Driver -TimeoutSeconds 240 `
                    -Description 'the cancellation dialog' `
                    -Probe {
                    $handle = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$worker.Job.ProcessId, 'StoneText')
                    if ($handle -eq [IntPtr]::Zero) { return $null }
                    $dialogState.lines = Read-MessageBoxText $handle
                    $text = $dialogState.lines -join ' '
                    if ($text -match 'cancel' -or $text -match 'terminated') { $dialogState.hwnd = $handle; return $handle }
                    return $null
                } -StateOf {
                    param($value)
                    if ($null -eq $value) { 'no cancellation dialog' } else { "dialog text '$(($dialogState.lines -join ' | '))'" }
                }
                $dialog = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$cancelHwnd)
                Save-UiaScreenshot -Driver $worker.Driver -Element $dialog -Name 'cancel-dialog'
                $lines = @($dialogState.lines)
                if ((($lines -join ' ') -notmatch 'cancel') -and (($lines -join ' ') -notmatch 'terminated')) {
                    throw ('cancellation dialog text unexpected: ' + ($lines -join ' | '))
                }
                Invoke-OkButton $dialog
                $dismissed = Wait-UiaWindowClosed -Driver $worker.Driver -WindowHandle ([IntPtr]$cancelHwnd) -TimeoutSeconds 10 -Optional `
                    -Description 'the cancellation dialog to dismiss after OK' `
                    -EachPoll { Invoke-OkButton $dialog | Out-Null }
                if ($null -eq $dismissed) { throw 'Cancel dialog did not dismiss.' }
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'cancel-dialog'; text = ($lines -join ' | ') })

                # No review rows may exist, and the spent conversion keeps Analyze
                # gated until a fresh import (the cancelled attempt was the one attempt).
                $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
                $rowCount = 0
                $live = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$window.Current.NativeWindowHandle)
                if ($null -ne $live) {
                    foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
                        if ($element.Current.Name -match '^\d+\. .+ dialogue passages?') { $rowCount++ }
                    }
                }
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'settled'; reviewRowCount = $rowCount; analyzeGated = (Wait-ButtonDisabled $live 'AnalyzeButton') })
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-gone'; workerGone = (Wait-WorkerPythonGone 90) })
                Close-AppWindow $window
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
            }
            'shutdown' {
                # Closing during analysis: the app must drain the analysis gracefully and
                # exit on its own; the parent's exit wait is the proof, so no close wait here.
                Request-AppClose $window
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'close-requested-during-analysis' })
            }
            'kill' {
                # Parent kills the app process hard; kill-on-close job must reap the worker.
                Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-observed-awaiting-kill' })
            }
        }
    } `
    -Verdict 'AnalysisInterrupt'
