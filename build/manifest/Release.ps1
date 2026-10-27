<#
.SYNOPSIS
    The whole-release sections: the FFmpeg pair and the tree totals.

.DESCRIPTION
    Loaded by build/BundleManifest.ps1 after Models.ps1. These two records describe the release as a
    whole rather than one subtree: the FFmpeg tools the export path shells out to (and the absence of
    ffplay), and the size of the tree in the four areas the spec sizes by.
#>

# The FFmpeg pair the export path shells out to, hashed where it ships, plus the absence of
# ffplay: a player next to a server binary is dead weight the spec forbids.
function Get-BundleFfmpegSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $FfmpegPin)

    $directory = [string]$FfmpegPin.staged_path
    if (-not $directory) { throw 'ffmpeg-manifest.json records no staged_path.' }
    $tools = [System.Collections.Generic.List[object]]::new()
    foreach ($tool in @($FfmpegPin.tools)) {
        $relative = "$directory/$($tool.name)"
        $record = Get-BundleFileRecord -Release $Release -Relative $relative
        $tools.Add([ordered]@{
                name   = [string]$tool.name
                path   = $record.path
                bytes  = $record.bytes
                sha256 = $record.sha256
            })
    }
    if ($tools.Count -lt 1) { throw 'ffmpeg-manifest.json pins no tools.' }
    $ffplay = "$directory/ffplay.exe"
    if (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $ffplay)) {
        throw "the release ships $ffplay; the bundle carries ffmpeg and ffprobe only."
    }
    return [ordered]@{
        version          = [string]$FfmpegPin.version
        directory        = $directory
        tools            = @($tools | Sort-Object -Property name)
        required_encoder = [string]$FfmpegPin.required_encoder
        libopus_required = ([string]$FfmpegPin.required_encoder -eq 'libopus')
        ffplay_present   = $false
    }
}

# --- bundle totals -------------------------------------------------------------------

# The release's own tree, measured once: total size and the four areas the spec sizes by.
function Get-BundleTotals {
    param([Parameter(Mandatory)] [string]$Release)

    $index = @(Get-BundleFileIndex -Release $Release -ExcludeRelative $script:BundleManifestFileName)
    $runtime = Measure-BundleIndex -Index $index -Prefix 'runtime/'
    $models = Measure-BundleIndex -Index $index -Prefix 'models/'
    $workers = Measure-BundleIndex -Index $index -Prefix 'workers/'
    $total = [long]0
    foreach ($file in $index) { $total += [long]$file.bytes }
    $app = $total - $runtime.bytes - $models.bytes - $workers.bytes
    return [ordered]@{
        total_bytes = $total
        total_files = $index.Count
        areas       = [ordered]@{
            runtime = $runtime
            models  = $models
            workers = $workers
            app     = [ordered]@{ bytes = $app; files = $index.Count - $runtime.files - $models.files - $workers.files }
        }
    }
}
