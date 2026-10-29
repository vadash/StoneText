<#
.SYNOPSIS
    The whole-release sections: the FFmpeg pair, the Phonon stage and the tree totals.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Models.ps1. These records describe the release as a
    whole rather than one subtree: the FFmpeg tools the export path shells out to (and the absence of
    ffplay), the staged Phonon runtime the speech path shells out to with the model directory and
    voice catalog it loads, and the size of the tree in the four areas the spec sizes by.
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

# The staged Phonon runtime the speech path shells out to: one pinned tool, the model
# directory it loads, and the catalog with the voice tensors it names. Every record is read
# from the release's own bytes, so a stage that landed the wrong file is recorded as the
# wrong file rather than as a pin the release never met.
function Get-BundlePhononSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PhononPin)

    $directory = [string]$PhononPin.staged_path
    if (-not $directory) { throw 'phonon-manifest.json records no staged_path.' }
    if (-not (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $directory) -PathType Container)) {
        throw "the release carries no Phonon stage at $directory; run build/Invoke-Checks.ps1 -Mode Publish to stage it."
    }
    $tools = @($PhononPin.tools)
    if ($tools.Count -ne 1) {
        throw "phonon-manifest.json pins $($tools.Count) tools; the bundle carries exactly one (ptts.exe)."
    }
    $tool = $tools[0]
    $executable = Get-BundleFileRecord -Release $Release -Relative "$directory/$([string]$tool.name)"

    $modelDirectory = "$directory/$([string]$PhononPin.model.directory)"
    $modelFiles = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @($PhononPin.model.files)) {
        $modelFiles.Add((Get-BundleFileRecord -Release $Release -Relative "$modelDirectory/$([string]$file.name)"))
    }
    if ($modelFiles.Count -lt 1) { throw 'phonon-manifest.json pins no model files.' }

    $catalog = Get-BundleFileRecord -Release $Release -Relative "$directory/$([string]$PhononPin.catalog.name)"
    $voicesDirectory = "$directory/$([string]$PhononPin.catalog.directory)"
    $voices = [System.Collections.Generic.List[object]]::new()
    foreach ($voice in @($PhononPin.catalog.voices)) {
        $record = Get-BundleFileRecord -Release $Release -Relative "$directory/$([string]$voice.filename)"
        $voices.Add([ordered]@{
                voice_id = [string]$voice.voice_id
                path     = $record.path
                bytes    = $record.bytes
                sha256   = $record.sha256
            })
    }
    if ($voices.Count -lt 1) { throw 'phonon-manifest.json pins no voices.' }

    return [ordered]@{
        version          = [string]$PhononPin.version
        reported_version = [string]$PhononPin.reported_version
        directory        = $directory
        executable       = [ordered]@{
            name   = [string]$tool.name
            path   = $executable.path
            bytes  = $executable.bytes
            sha256 = $executable.sha256
        }
        model            = [ordered]@{
            directory = $modelDirectory
            files     = @($modelFiles | Sort-Object -Property path)
        }
        catalog          = [ordered]@{
            path      = $catalog.path
            directory = $voicesDirectory
            bytes     = $catalog.bytes
            sha256    = $catalog.sha256
            voices    = @($voices | Sort-Object -Property path)
        }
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
