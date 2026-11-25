<#
.SYNOPSIS
    Fetches and stages the pinned Calibre runtime used for EPUB-to-TXT conversion.

.DESCRIPTION
    Install-CalibreUnit verifies the official MSI hash, extracts it with an administrative
    install into .work/cache/vendor/calibre, and checks the nested converter and runtime files.
    Copy-CalibreTree copies the complete Calibre2 tree into <bundle>/runtime/calibre and writes
    the license and corresponding-source notice. Nothing downloads at product run time.
#>

$script:CalibreManifestFileName = 'calibre-manifest.json'

function Get-CalibrePin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "Calibre manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    if ([string]$pin.sha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw "Calibre manifest does not contain a valid SHA-256 pin."
    }
    return $pin
}

function Get-CalibrePaths {
    param([Parameter(Mandatory)] $Paths)

    $pin = Get-CalibrePin -ManifestPath (Join-Path $Paths.Repo ('build/' + $script:CalibreManifestFileName))
    $root = Join-Path $Paths.CacheVendor ([string]$pin.cache_root)
    $tree = Join-Path $root ([string]$pin.installer_tree)
    return [pscustomobject]@{
        Pin     = $pin
        Archive = Join-Path $Paths.CacheDownloads ([string]$pin.download_name)
        Root    = $root
        Tree    = $tree
    }
}

function Assert-CalibreTree {
    param([Parameter(Mandatory)] $Calibre)

    foreach ($relative in @($Calibre.Pin.required_paths)) {
        $path = Join-Path $Calibre.Tree ([string]$relative)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "The staged Calibre tree is incomplete: $path is missing."
        }
    }
}

function Install-CalibreUnit {
    param([Parameter(Mandatory)] $Paths)

    $calibre = Get-CalibrePaths -Paths $Paths
    Get-BuildDownload -Uri ([string]$calibre.Pin.url) -Path $calibre.Archive `
        -Label "Calibre installer $($calibre.Pin.version)" | Out-Null
    $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $calibre.Archive).Hash
    if ($actualHash -ine ([string]$calibre.Pin.sha256)) {
        throw "Calibre installer SHA-256 mismatch: expected $($calibre.Pin.sha256), got $actualHash."
    }

    Remove-BuildChildren -Root $calibre.Root
    Invoke-Child -Name 'calibre-install' -FilePath 'msiexec.exe' `
        -ArgumentList @('/a', $calibre.Archive, '/qn', "TARGETDIR=$($calibre.Root)") `
        -WorkingDirectory $Paths.Temp -DeadlineSeconds 600 | Out-Null
    Assert-CalibreTree -Calibre $calibre
    return $calibre.Tree
}

function Get-CalibreStagedTree {
    param([Parameter(Mandatory)] $Paths)

    $calibre = Get-CalibrePaths -Paths $Paths
    if (-not (Test-Path -LiteralPath $calibre.Tree -PathType Container)) {
        throw 'Calibre cache is not ready - run build/Invoke-Fetch.ps1'
    }
    Assert-CalibreTree -Calibre $calibre
    return $calibre.Tree
}

function Copy-CalibreTree {
    param(
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] [string]$Destination
    )

    $calibre = Get-CalibrePaths -Paths $Paths
    $source = Get-CalibreStagedTree -Paths $Paths
    $staged = Join-Path $Destination (([string]$calibre.Pin.staged_path) -replace '/', '\')
    New-Item -ItemType Directory -Force -Path $staged | Out-Null
    Invoke-Robocopy -Name 'calibre-bundle' -Source $source -Destination $staged `
        -ArgumentList @('/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1') `
        -DeadlineSeconds $script:BuildRobocopyDeadlineSeconds | Out-Null

    foreach ($relative in @($calibre.Pin.required_paths)) {
        $path = Join-Path $staged ([string]$relative)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "The bundled Calibre tree is incomplete: $path is missing."
        }
    }

    $notice = @"
Third-party and corresponding-source notice

This folder contains the unmodified Calibre $($calibre.Pin.version) Windows runtime.
Calibre is licensed under the GNU General Public License, version 3 or later; see LICENSE.

Calibre corresponding source:
$($calibre.Pin.source_url)

The Calibre runtime includes third-party open-source components. Their source code and
license texts are included in the Calibre corresponding-source distribution. Those
components retain their respective licenses.

Official installer SHA-256: $($calibre.Pin.sha256)
"@
    $noticePath = Join-Path $staged ([string]$calibre.Pin.notice_file)
    [System.IO.File]::WriteAllText($noticePath, ($notice -replace "`r`n", "`n"),
        [System.Text.UTF8Encoding]::new($false))
    return $staged
}
