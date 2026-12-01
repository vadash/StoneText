<#
.SYNOPSIS
    Settings fixture staging: a staged app copy plus one empty data root.

.DESCRIPTION
    The scenario launches from its own app copy, never from the publish folder:
    Start-StoneText rewrites the launched config.json in place, so running on the
    publish folder would leave a scratch data_root in the shipping bundle.
#>

function Invoke-SettingsPrepare {
    param($smoke)
    $appDir = Join-Path $smoke.SmokeRoot 'settings-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-Robocopy -Name 'settings app staging' `
        -Source $smoke.PublishDir -Destination $appDir `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-settings'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    return @{ AppDir = $appDir; DataRoot = $dataRoot }
}
