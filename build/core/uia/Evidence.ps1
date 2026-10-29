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
