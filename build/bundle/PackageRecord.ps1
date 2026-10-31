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

# True when a RECORD row's relative path names a console-script launcher: pip writes those
# beside a --target install, under bin/ (Scripts/ on some schemes), and each launcher embeds an
# absolute interpreter path.
function Test-BundleLauncherRecordPath {
    param([Parameter(Mandatory)] [string]$Relative)

    $stripped = ($Relative -replace '^(?:[.][.][/\\])+', '') -replace '\\', '/'
    return [bool]($stripped -match '^(?:bin|Scripts)/')
}

# True when a vendored tree carries no launcher: no bin directory and no RECORD row that names
# one. The resolve guard uses it, so a tree resolved before the strip existed is re-resolved
# instead of reused, and never reaches a bundle.
function Test-VendoredConsoleScriptsAbsent {
    param([Parameter(Mandatory)] [string]$PackagesRoot)

    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    if (-not (Test-Path -LiteralPath $rootFull -PathType Container)) { return $true }
    if (Test-Path -LiteralPath (Join-Path $rootFull 'bin')) { return $false }
    foreach ($dist in @(Get-ChildItem -LiteralPath $rootFull -Directory -Force -Filter '*.dist-info')) {
        $recordPath = Join-Path $dist.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (Test-BundleLauncherRecordPath -Relative ($line -split ',', 2)[0]) { return $false }
        }
    }
    return $true
}

# Drops the console-script launchers pip writes beside a --target install, and the RECORD rows
# that name them. A launcher embeds the absolute path of the interpreter that installed it, so a
# RECORD listing one hashes differently on every machine, and the committed worker manifest could
# never reproduce on a second one. The embeddable runtime launches python.exe directly and never
# runs those launchers, so dropping them leaves only wheel bytes under every remaining hash.
# Returns how many RECORD rows were dropped.
function Remove-VendoredConsoleScripts {
    param([Parameter(Mandatory)] [string]$PackagesRoot)

    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    $dropped = 0
    foreach ($dist in @(Get-ChildItem -LiteralPath $rootFull -Directory -Force -Filter '*.dist-info')) {
        $recordPath = Join-Path $dist.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
        $kept = [System.Collections.Generic.List[string]]::new()
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (-not $line.Trim()) { continue }
            if (Test-BundleLauncherRecordPath -Relative ($line -split ',', 2)[0]) { $dropped++; continue }
            $kept.Add($line)
        }
        [System.IO.File]::WriteAllText($recordPath, (($kept -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    }
    $scripts = Join-Path $rootFull 'bin'
    if (Test-Path -LiteralPath $scripts) { Remove-Item -LiteralPath $scripts -Recurse -Force }
    return $dropped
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
    # A spec without a Patch record exposes no targets, which binds as one empty string.
    $patchedFull = @($PatchedRelative | Where-Object { $_ } | ForEach-Object { Resolve-BundleRecordTarget -PackagesRoot $rootFull -Relative $_ })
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

# Synthetic proof of the launcher strip and its guard: a tree that carries a launcher row and a
# bin directory is reported as unstripped, the strip drops exactly that row and the bin tree,
# keeps the package row it does not own, and a second pass changes nothing.
function Invoke-VendoredConsoleScriptsSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'console-script-fixture'
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin'), (Join-Path $root 'fixture-1.0.dist-info') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'bin/fixture.exe') -Value 'launcher' -Encoding ASCII
    $record = Join-Path $root 'fixture-1.0.dist-info/RECORD'
    [System.IO.File]::WriteAllText($record,
        "../../bin/fixture.exe,sha256=AAAA,8`nfixture/mod.py,sha256=BBBB,1`n",
        [System.Text.UTF8Encoding]::new($false))

    if (Test-VendoredConsoleScriptsAbsent -PackagesRoot $root) {
        throw 'a vendored tree carrying a console-script launcher was reported as stripped.'
    }
    $dropped = Remove-VendoredConsoleScripts -PackagesRoot $root
    if ($dropped -ne 1) { throw "the launcher strip dropped $dropped RECORD rows; the fixture holds 1." }
    if (Test-Path -LiteralPath (Join-Path $root 'bin')) { throw 'the launcher strip kept the bin tree.' }
    if (-not (Test-VendoredConsoleScriptsAbsent -PackagesRoot $root)) {
        throw 'a stripped vendored tree still reports console-script launchers.'
    }
    $kept = @(Get-Content -LiteralPath $record | Where-Object { $_ -like '*mod.py*' })
    if ($kept.Count -ne 1) { throw 'the launcher strip removed a package row it does not own.' }
    if ((Remove-VendoredConsoleScripts -PackagesRoot $root) -ne 0) {
        throw 'the launcher strip is not idempotent: a second pass dropped rows.'
    }
    Remove-Item $root -Recurse -Force
    Write-Host 'console-script strip: launcher detected, stripped, guard true, second pass clean'
}
