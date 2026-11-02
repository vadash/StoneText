<#
.SYNOPSIS
    ThemeToggle fixture staging: one empty data root with no saved window state.
#>

function Invoke-ThemeTogglePrepare {
    param($smoke)
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-theme-toggle'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    # The scenario proves the first launch starts Dark with no saved choice, so an earlier
    # run's window.json must not survive into this one.
    Remove-Item (Join-Path $dataRoot 'window.json') -Force -ErrorAction SilentlyContinue
    return @{ DataRoot = $dataRoot }
}
