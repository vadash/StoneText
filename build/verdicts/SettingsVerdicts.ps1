<#
.SYNOPSIS
    Verdict for the Settings desktop-smoke scenario.

.DESCRIPTION
    A pure verdict: it reads the evidence document it is given, appends every failed criterion
    name to $Failed, and never throws on a missing step.
#>

# Settings: the screen seeded Edge sockets from config.json (2), the field commit wrote the edited
# value (3) to the same file, the status line named the restart, and the app exited cleanly.
function Invoke-SettingsVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $seeded = Get-VerdictStep -Steps $steps -Name 'seeded-edge'
    $note = Get-VerdictStep -Steps $steps -Name 'restart-note'
    $preview = Get-VerdictStep -Steps $steps -Name 'preview-button'
    $saved = Get-VerdictStep -Steps $steps -Name 'saved-config'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'seeded-edge.value' `
        -Condition ($null -ne $seeded -and [string]$seeded.value -eq '2')
    Add-VerdictFailure -Failed $Failed -Name 'restart-note.text' `
        -Condition ($null -ne $note -and [string]$note.text -match 'Restart StoneText')
    Add-VerdictFailure -Failed $Failed -Name 'preview-button.present' `
        -Condition ($null -ne $preview -and [bool]$preview.present)
    Add-VerdictFailure -Failed $Failed -Name 'preview-button.enabled' `
        -Condition ($null -ne $preview -and [bool]$preview.enabled)
    Add-VerdictFailure -Failed $Failed -Name 'saved-config.edgeConcurrency' `
        -Condition ($null -ne $saved -and [bool]$saved.present -and [int]$saved.edgeConcurrency -eq 3)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
}
