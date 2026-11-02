<#
.SYNOPSIS
    Settings fixture staging: one empty data root.

.DESCRIPTION
    The app rewrites its own config.json on every launch through Write-AppConfig, so the
    seeded values come from that file and no saved settings need staging here.
#>

function Invoke-SettingsPrepare {
    param($smoke)
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-settings'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    return @{ DataRoot = $dataRoot }
}
