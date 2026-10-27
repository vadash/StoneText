<#
.SYNOPSIS
    Saves a PNG screenshot of one element's native window under the evidence directory.

.PARAMETER Name
    Base file name; the file lands at <EvidenceDirectory>/<Name>.png.
#>
function Save-UiaScreenshot {
    param(
        [Parameter(Mandatory)] $Driver,
        [Parameter(Mandatory)] $Element,
        [Parameter(Mandatory)] [string]$Name
    )

    if (-not $Driver.EvidenceDirectory) { throw 'UIA screenshot needs an evidence directory.' }
    if (-not (Test-Path -LiteralPath $Driver.EvidenceDirectory)) {
        throw ("UIA screenshot evidence directory does not exist: " + $Driver.EvidenceDirectory)
    }
    $hwnd = [IntPtr]$Element.Current.NativeWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) { return }
    $rect = New-Object StoneTextSmoke.Launcher+RECT
    [void][StoneTextSmoke.Launcher]::GetWindowRect($hwnd, [ref]$rect)
    $width = [Math]::Max(1, $rect.Right - $rect.Left)
    $height = [Math]::Max(1, $rect.Bottom - $rect.Top)
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    [void][StoneTextSmoke.Launcher]::PrintWindow($hwnd, $hdc, [uint32]2)  # PW_RENDERFULLCONTENT
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    try {
        $bitmap.Save((Join-Path $Driver.EvidenceDirectory "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $bitmap.Dispose()
    }
}

<#
.SYNOPSIS
    Proves the driver refuses what it cannot wait on: a negative timeout, a selector outside the
    three scopes, and an unsatisfied wait that reports nothing. Runs with no desktop.
#>
function Invoke-UiaDriverSelfTest {
    $driver = New-UiaDriver -TimeoutSeconds 5

    # A negative timeout would mean "wait forever"; an unbounded wait hides a hung desktop.
    $negative = ''
    try { Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds -1 } catch { $negative = [string]$_.Exception.Message }
    if ($negative -notlike '*must not be negative*') {
        throw "UIA driver self-test: a negative wait timeout was not refused: '$negative'"
    }

    # A selector outside the three scopes must never reach a tree walk; naming the allowed set
    # is what tells the caller it is the selector that is wrong.
    $malformed = ''
    try { Find-UiaElement -Scope 'Sideways' } catch { $malformed = [string]$_.Exception.Message }
    if ($malformed -notlike '*Descendants,Children,Subtree*') {
        throw "UIA driver self-test: a malformed selector scope was not refused by name: '$malformed'"
    }

    # A wait that never sees its condition must name the awaited state, never return silently.
    $timeout = ''
    try {
        Wait-UiaCondition -Driver $driver -Description 'the missing button' -PollMilliseconds 25 -TimeoutSeconds 1 `
            -Probe { $null } -StateOf { 'element not found' } | Out-Null
    } catch { $timeout = [string]$_.Exception.Message }
    if ($timeout -notlike '*the missing button*' -or $timeout -notlike '*element not found*') {
        throw "UIA driver self-test: the timeout did not name the awaited state: '$timeout'"
    }

    Write-Host 'UIA driver self-test passed: a negative timeout, a malformed selector scope and an unsatisfied wait are refused.'
}
