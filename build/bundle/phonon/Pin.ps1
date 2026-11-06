<#
.SYNOPSIS
    Loads the Phonon component pin.

.DESCRIPTION
    Loaded first by build/bundle/PhononBundle.ps1.

    The pin is a list of components. Each component owns its archive, its staged path, its tools,
    its libraries, its model set and its voice catalog, and a component is a whole staged folder.
    The CPU component stages at runtime/phonon and the CUDA component at runtime/phonon-cuda, as
    siblings: a staged path is whole and independent, never nested under another one.

    This loader returns the pin as read. Nothing in the build validates its shape, hash or byte
    counts, so a pin edited by hand reaches the downloader directly and a changed URL or file
    name is taken at face value.
#>

<#
.SYNOPSIS
    Loads the Phonon component pin.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.OUTPUT
    The root pin record. Its .components array carries one component per staged folder, each with
    id, version, url, archive_root, staged_path, tools, libraries, reported_version, model, and
    catalog.
#>
function Get-PhononPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "Phonon manifest is missing: $ManifestPath."
    }
    return Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
}
