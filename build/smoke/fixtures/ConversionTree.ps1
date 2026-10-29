# The conversion work tree the conversion scenarios observe: a per-conversion directory under the
# run's data root that holds the snapshot and recovery records, and the status line the screen
# shows while that conversion runs. Test infrastructure only; product code untouched.
function Get-ConversionTree {
    # The work directories that hold both records right now, so a directory caught between the
    # two writes is not a tree yet.
    param([string]$Parent)
    if (-not (Test-Path -LiteralPath $Parent)) { return @() }
    return @(Get-ChildItem -LiteralPath $Parent -Directory | Where-Object {
            (Test-Path -LiteralPath (Join-Path $_.FullName 'snapshot.json')) -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'recovery.json'))
        })
}

function Read-ConversionStatus {
    # The conversion status line's text, or empty while the element is absent.
    param([IntPtr]$MainHwnd)
    $element = Find-ElementById $MainHwnd 'ConversionStatus'
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}
