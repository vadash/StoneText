<#
.SYNOPSIS
    The one RECORD rule: how a RECORD entry resolves against the vendored packages root, and how
    the launcher rows are stripped from it.

.DESCRIPTION
    Shared by the worker runtime rail and the staging passes, so the --target prefix rule and the
    launcher strip each exist once. Both owners dot-source this file; it defines functions only
    and emits nothing at load.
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

# Drops the console-script launchers pip writes beside a --target install, and the RECORD rows
# that name them. A launcher embeds the absolute path of the interpreter that installed it, so a
# shipped tree carrying one would differ on every machine. The embeddable runtime launches
# python.exe directly and never runs those launchers, so dropping them leaves only wheel bytes.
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

# Removes C/C++ build artifacts, bytecode caches, and package test suites from a vendored
# packages tree, then drops the RECORD rows whose files are gone so every distribution's RECORD
# stays internally consistent. Never touches .py/.pyd/.dll/.so/data files, metadata, or the
# `testing` directories numpy/torch/scipy import at runtime. Returns Files, Directories, Bytes,
# and RecordRows.
function Remove-VendoredBuildArtifacts {
    param([Parameter(Mandatory = $true)] [string]$PackagesRoot)

    $root = [System.IO.Path]::GetFullPath($PackagesRoot)
    $staticExtensions = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($extension in @('.lib', '.a', '.pdb')) { [void]$staticExtensions.Add($extension) }
    $headerExtensions = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($extension in @('.h', '.hpp', '.cuh', '.inl')) { [void]$headerExtensions.Add($extension) }
    $buildSourceExtensions = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($extension in @('.h', '.hpp', '.cuh', '.inl', '.pxd', '.pyx', '.c', '.cpp', '.cc', '.cu')) {
        [void]$buildSourceExtensions.Add($extension)
    }

    function Test-PackageMetadataPath {
        param([string]$Relative)
        foreach ($segment in ($Relative -split '[\\/]')) {
            if ($segment.EndsWith('.dist-info', [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
        }
        return $false
    }

    function Test-UnderDirectory {
        param([string]$FullName, $Directories)
        foreach ($directory in $Directories) {
            if ($FullName.StartsWith($directory.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                return $true
            }
        }
        return $false
    }

    # Whole test directories and pure-header include directories go first; shallowest first so an
    # outer include (torch/include) covers its nested copies without a second recursive walk.
    $markedDirectories = [System.Collections.Generic.List[string]]::new()
    $markedSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $directories = @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force | Sort-Object { $_.FullName.Length })
    foreach ($directory in $directories) {
        $relative = $directory.FullName.Substring($root.Length + 1)
        if (Test-UnderDirectory -FullName $directory.FullName -Directories $markedDirectories) { continue }
        # Bytecode caches are never metadata, even when pip leaves one under .dist-info.
        if ($directory.Name -ieq '__pycache__') {
            $markedDirectories.Add($directory.FullName)
            [void]$markedSet.Add($directory.FullName)
            continue
        }
        if (Test-PackageMetadataPath -Relative $relative) { continue }
        $mark = $false
        if ($directory.Name -ieq 'tests') {
            $mark = $true
        } elseif ($directory.Name -ieq 'test' -and $relative -match '(?i)(^|\\)torch\\test$') {
            $mark = $true
        } elseif ($directory.Name -ieq 'include') {
            $onlyHeaders = $true
            foreach ($file in @(Get-ChildItem -LiteralPath $directory.FullName -Recurse -File -Force)) {
                if (-not $headerExtensions.Contains($file.Extension)) {
                    $onlyHeaders = $false
                    break
                }
            }
            if ($onlyHeaders) { $mark = $true }
        }
        if ($mark) {
            $markedDirectories.Add($directory.FullName)
            [void]$markedSet.Add($directory.FullName)
        }
    }

    $markedFiles = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force)) {
        $relative = $file.FullName.Substring($root.Length + 1)
        if (Test-PackageMetadataPath -Relative $relative) { continue }
        if (Test-UnderDirectory -FullName $file.FullName -Directories $markedDirectories) { continue }
        $delete = $false
        if ($staticExtensions.Contains($file.Extension)) {
            $delete = $true
        } elseif ($buildSourceExtensions.Contains($file.Extension)) {
            $segments = $relative -split '[\\/]'
            for ($index = 0; $index -lt $segments.Length - 1; $index++) {
                if ($segments[$index] -ieq 'include' -or $segments[$index] -ieq 'cmake') {
                    $delete = $true
                    break
                }
            }
        }
        if ($delete) { $markedFiles.Add($file) }
    }

    $deletedFiles = 0
    [long]$deletedBytes = 0
    $deletedDirectories = 0
    foreach ($directory in $markedDirectories) {
        foreach ($file in @(Get-ChildItem -LiteralPath $directory -Recurse -File -Force)) {
            $deletedFiles++
            $deletedBytes += $file.Length
        }
        Remove-Item -LiteralPath $directory -Recurse -Force
        $deletedDirectories++
    }
    foreach ($file in $markedFiles) {
        if (-not (Test-Path -LiteralPath $file.FullName -PathType Leaf)) { continue }
        $deletedFiles++
        $deletedBytes += $file.Length
        Remove-Item -LiteralPath $file.FullName -Force
    }

    # Deepest-first empty-directory sweep so stripping headers leaves no skeleton behind.
    $remaining = @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force |
        Sort-Object { ($_.FullName.Substring($root.Length) -split '[\\/]').Count } -Descending)
    foreach ($directory in $remaining) {
        if (-not (Test-Path -LiteralPath $directory.FullName -PathType Container)) { continue }
        $relative = $directory.FullName.Substring($root.Length + 1)
        if (Test-PackageMetadataPath -Relative $relative) { continue }
        if (@(Get-ChildItem -LiteralPath $directory.FullName -Force | Select-Object -First 1).Count -eq 0) {
            Remove-Item -LiteralPath $directory.FullName -Force
            $deletedDirectories++
        }
    }

    $droppedRows = 0
    foreach ($distInfo in @(Get-ChildItem -LiteralPath $root -Directory -Filter '*.dist-info' -Force)) {
        $recordPath = Join-Path $distInfo.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
        $kept = [System.Collections.Generic.List[string]]::new()
        $changed = $false
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (-not $line.Trim()) { continue }
            $relative = ($line -split ',', 2)[0]
            $target = Resolve-BundleRecordTarget -PackagesRoot $root -Relative $relative
            if (Test-Path -LiteralPath $target -PathType Leaf) {
                $kept.Add($line)
            } else {
                $droppedRows++
                $changed = $true
            }
        }
        if ($changed) {
            [System.IO.File]::WriteAllText($recordPath, (($kept -join "`n") + "`n"),
                [System.Text.UTF8Encoding]::new($false))
        }
    }

    return [pscustomobject]@{
        Files       = $deletedFiles
        Directories = $deletedDirectories
        Bytes       = $deletedBytes
        RecordRows  = $droppedRows
    }
}

