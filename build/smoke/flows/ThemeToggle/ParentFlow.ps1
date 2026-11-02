<#
.SYNOPSIS
    ThemeToggle parent phase: two launches on one empty data root, each worker reading the rail
    toggle's UIA name, with the first switching to Light and closing through the save path.
#>

function Get-ThemeToggleWorkerName {
    param($Job)
    $step = Get-VerdictStep -Steps $Job.steps -Name 'toggle-name'
    if ($null -eq $step) { return '' }
    return [string]$step.name
}

function Read-SavedThemeMode {
    param([string]$DataRoot)
    $windowPath = Join-Path $DataRoot 'window.json'
    if (-not (Test-Path $windowPath)) { return @{ present = $false; themeMode = '' } }
    $mode = ''
    try {
        $mode = [string]((Get-Content $windowPath -Raw) | ConvertFrom-Json).themeMode
    } catch {
        $mode = ''
    }
    return @{ present = $true; themeMode = $mode }
}

function Invoke-ThemeToggleParentFlow {
    param($smoke, $fixture)
    $dataRoot = $fixture.DataRoot
    $first = $smoke.StartApp(@{
            AppDir = $smoke.PublishDir; DataRoot = $dataRoot; Tag = 'theme-toggle-first'
        })
    try {
        $firstJob = $smoke.InvokeWorker(@{
                Scenario = 'ThemeToggle'; ProcessId = $first.Pid; TimeoutSeconds = 90
                ExpectedName = 'Switch to light mode'; Toggle = $true
            })
        $firstExit = $smoke.WaitExit($first, 30)
    } finally {
        $smoke.StopApp($first)
    }
    $saved = Read-SavedThemeMode -DataRoot $dataRoot

    $second = $smoke.StartApp(@{
            AppDir = $smoke.PublishDir; DataRoot = $dataRoot; Tag = 'theme-toggle-second'
        })
    try {
        $secondJob = $smoke.InvokeWorker(@{
                Scenario = 'ThemeToggle'; ProcessId = $second.Pid; TimeoutSeconds = 90
                ExpectedName = 'Switch to dark mode'; Toggle = $false
            })
        $secondExit = $smoke.WaitExit($second, 30)
    } finally {
        $smoke.StopApp($second)
    }

    $firstToggleName = Get-ThemeToggleWorkerName -Job $firstJob
    $secondToggleName = Get-ThemeToggleWorkerName -Job $secondJob
    $steps = New-EvidenceStepList
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'first-toggle'; name = $firstToggleName; expected = 'Switch to light mode'
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'first-exit'; exitCode = $firstExit
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'first-worker'; ok = [bool]$firstJob.ok; error = $firstJob.error; steps = $firstJob.steps
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'saved-theme'; present = [bool]$saved.present; themeMode = $saved.themeMode
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'second-toggle'; name = $secondToggleName; expected = 'Switch to dark mode'
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'second-exit'; exitCode = $secondExit
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'second-worker'; ok = [bool]$secondJob.ok; error = $secondJob.error; steps = $secondJob.steps
        })
    return @{
        Steps  = $steps
        Report = [ordered]@{
            dataRoot         = $dataRoot
            firstToggleName  = $firstToggleName
            firstExitCode    = $firstExit
            savedThemeMode   = $saved.themeMode
            secondToggleName = $secondToggleName
            secondExitCode   = $secondExit
        }
    }
}
