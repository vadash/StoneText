<#
.SYNOPSIS
    Settings parent phase: one launch on the empty data root, then the rewritten config.json and
    the exit code observed after the worker closed the window.
#>

function Read-SettingsConfig {
    param([string]$AppDir)
    $path = Join-Path $AppDir 'config.json'
    if (-not (Test-Path -LiteralPath $path)) { return @{ present = $false; edgeConcurrency = 0 } }
    $config = (Get-Content -LiteralPath $path -Raw -Encoding UTF8) | ConvertFrom-Json
    return @{ present = $true; edgeConcurrency = [int]$config.edge.concurrency }
}

function Get-SettingsWorkerStep {
    param($Job, [string]$Name)
    return (Get-VerdictStep -Steps $Job.steps -Name $Name)
}

function Invoke-SettingsParentFlow {
    param($smoke, $fixture)
    $app = $smoke.StartApp(@{
            AppDir = $smoke.PublishDir; DataRoot = $fixture.DataRoot; Tag = 'settings-run'
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'Settings'; ProcessId = $app.Pid; TimeoutSeconds = 90
            })
        $exitCode = $smoke.WaitExit($app, 30)
    } finally {
        $smoke.StopApp($app)
    }
    $config = Read-SettingsConfig -AppDir $smoke.PublishDir

    $seeded = Get-SettingsWorkerStep -Job $job -Name 'seeded-edge'
    $note = Get-SettingsWorkerStep -Job $job -Name 'restart-note'
    $preview = Get-SettingsWorkerStep -Job $job -Name 'preview-button'
    $steps = New-EvidenceStepList
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'app-exit'; exitCode = $exitCode })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'seeded-edge'; value = [string]$seeded.value
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'restart-note'; text = [string]$note.text
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'preview-button'; present = [bool]$preview.present; enabled = [bool]$preview.enabled
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'saved-config'; present = [bool]$config.present; edgeConcurrency = [int]$config.edgeConcurrency
        })
    return @{
        Steps  = $steps
        Report = [ordered]@{
            dataRoot        = $fixture.DataRoot
            exitCode        = $exitCode
            seededEdge      = [string]$seeded.value
            restartNote     = [string]$note.text
            configPresent   = [bool]$config.present
            edgeConcurrency = [int]$config.edgeConcurrency
        }
    }
}
