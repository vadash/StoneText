<#
.SYNOPSIS
    ThemeToggle fixture staging: a staged app copy plus one empty data root with no saved window state.

.DESCRIPTION
    The scenario launches from its own app copy, never from the publish folder:
    Start-StoneText rewrites the launched config.json in place, so running on the
    publish folder would leave a scratch data_root in the shipping bundle.
#>

function Invoke-ThemeTogglePrepare {
    param($smoke)
    $appDir = Join-Path $smoke.SmokeRoot 'theme-toggle-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-Robocopy -Name 'theme toggle app staging' `
        -Source $smoke.PublishDir -Destination $appDir `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-theme-toggle'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    # The scenario proves the first launch starts Dark with no saved choice, so an earlier
    # run's window.json must not survive into this one.
    Remove-Item (Join-Path $dataRoot 'window.json') -Force -ErrorAction SilentlyContinue
    return @{ AppDir = $appDir; DataRoot = $dataRoot }
}
