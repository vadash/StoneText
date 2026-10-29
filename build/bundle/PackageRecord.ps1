<#
.SYNOPSIS
    The one RECORD rule: how a RECORD entry resolves against the vendored packages root, and how
    that whole root is verified.

.DESCRIPTION
    Shared by the staged worker bundle and the bundle manifest, so the --target prefix rule and
    the RECORD-to-disk proof each exist once. Both owners dot-source this file; it defines
    functions only and emits nothing at load.
#>

# The prefix a RECORD's relative entries resolve against, mirroring the vendoring rule: for
# --target installs a leading "../../" denotes the packages root itself, and any remaining
# parent segment escapes and is refused.
function Resolve-BundleRecordTarget {
    param([Parameter(Mandatory)] [string]$PackagesRoot, [Parameter(Mandatory)] [string]$Relative)

    $stripped = $Relative -replace '^(?:[.][.][/\\])+', ''
    if (($stripped -split '[\\/]') -contains '..') {
        throw "RECORD entry $Relative escapes the vendored packages root: $PackagesRoot"
    }
    return [System.IO.Path]::GetFullPath((Join-Path ([System.IO.Path]::GetFullPath($PackagesRoot)) $stripped))
}

# Deep-verifies one vendored packages root against its dist-info RECORDs: every listed file must
# be present at its recorded size and urlsafe-base64 SHA-256. Every dist-info sits directly under
# the root, so one pass covers the tree. Patched files are skipped because they are pinned
# individually with their after-patch hashes.
function Test-PackageRecordTree {
    param(
        [Parameter(Mandatory)] [string]$PackagesRoot,
        [string[]]$PatchedRelative = @()
    )

    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    $patchedFull = @($PatchedRelative | ForEach-Object { Resolve-BundleRecordTarget -PackagesRoot $rootFull -Relative $_ })
    foreach ($dist in @(Get-ChildItem -LiteralPath $rootFull -Directory -Force -Filter '*.dist-info')) {
        $distInfoName = $dist.Name
        $recordPath = Join-Path $dist.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) {
            throw "vendored distribution $distInfoName ships no RECORD at $recordPath"
        }
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (-not $line.Trim()) { continue }
            $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
            $relative = $fields[0].relativePath
            $hashField = $fields[0].hash
            $sizeField = $fields[0].size
            if (-not $hashField) { continue }
            $target = Resolve-BundleRecordTarget -PackagesRoot $rootFull -Relative $relative
            if ($patchedFull -contains $target) { continue }
            if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
                throw "vendored distribution $distInfoName is missing a recorded file: $relative ($target)"
            }
            $actualSize = (Get-Item -LiteralPath $target).Length
            if ($sizeField -and $actualSize -ne [int64]$sizeField) {
                throw "vendored distribution $distInfoName file $relative is $actualSize bytes, RECORD records $sizeField."
            }
            if (-not $hashField.StartsWith('sha256=')) {
                throw "vendored distribution $distInfoName file $relative carries an unsupported RECORD hash: $hashField."
            }
            $base64 = $hashField.Substring(7).Replace('-', '+').Replace('_', '/')
            switch ($base64.Length % 4) {
                2 { $base64 += '==' }
                3 { $base64 += '=' }
            }
            $expected = [System.BitConverter]::ToString([System.Convert]::FromBase64String($base64)).Replace('-', '').ToLowerInvariant()
            $actual = Get-BuildSha256 $target
            if ($actual -ne $expected) {
                throw "vendored distribution $distInfoName file $relative has sha256 $actual, RECORD records $expected; the shipped package tree is corrupt."
            }
        }
    }
}
