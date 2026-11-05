<#
.SYNOPSIS
    The whole-release sections: the FFmpeg pair, the Phonon components and the tree totals.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Models.ps1. These records describe the release as a
    whole rather than one subtree: the FFmpeg tools the export path shells out to (and the absence of
    ffplay), each staged Phonon component the speech path shells out to with its tools, model
    directory and voice catalog, and the size of the tree in the four areas the spec sizes by.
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

# The staged Phonon components the speech path shells out to: one section per pinned component,
# each with its own tools and native libraries, the model directory it loads, the catalog with
# the voice tensors it names, and the byte total of those records, which is the per-variant disk
# cost the release reports. Every record is read from the release's own bytes, so a stage that
# landed the wrong file is recorded as the wrong file rather than as a pin the release never met.
function Get-BundlePhononSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PhononPin)

    $components = @($PhononPin.components)
    if ($components.Count -lt 1) { throw 'phonon-manifest.json pins no components.' }
    $ids = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $directories = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($component in $components) {
        $id = [string]$component.id
        if (-not $id) { throw 'phonon-manifest.json pins a component with no id.' }
        $directory = [string]$component.staged_path
        if (-not $directory) { throw "phonon-manifest.json pins component '$id' with no staged_path." }
        if (-not $ids.Add($id)) { throw "phonon-manifest.json pins component '$id' twice." }
        if (-not $directories.Add($directory)) {
            throw "phonon-manifest.json pins component '$id' at the staged_path $directory, which another component already uses."
        }
        if (-not (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $directory) -PathType Container)) {
            throw "the release carries no Phonon stage for component '$id' at $directory; run build/Invoke-Checks.ps1 -Mode Publish -Manual to stage it."
        }
        $tools = @($component.tools)
        if ($tools.Count -lt 1) { throw "phonon-manifest.json pins no tools for component '$id'." }

        $toolRecords = [System.Collections.Generic.List[object]]::new()
        $toolNames = [System.Collections.Generic.List[string]]::new()
        foreach ($tool in $tools) {
            $name = [string]$tool.name
            $record = Get-BundleFileRecord -Release $Release -Relative "$directory/$name"
            $toolRecords.Add([ordered]@{
                    name   = $name
                    path   = $record.path
                    bytes  = $record.bytes
                    sha256 = $record.sha256
                })
            $toolNames.Add($name)
        }

        # A library shares the tools' folder but is never executed, so it gets its own recorded
        # list and must not reuse a tool's name: one name in one folder is one file.
        $libraryRecords = [System.Collections.Generic.List[object]]::new()
        foreach ($library in @($component.libraries)) {
            $name = [string]$library.name
            if (-not $name) { throw "phonon-manifest.json lists a library with no name for component '$id'." }
            if ($toolNames -contains $name) {
                throw "phonon-manifest.json names both a tool and a library '$name' for component '$id'; they cannot share $directory/$name."
            }
            $record = Get-BundleFileRecord -Release $Release -Relative "$directory/$name"
            $libraryRecords.Add([ordered]@{
                    name   = $name
                    path   = $record.path
                    bytes  = $record.bytes
                    sha256 = $record.sha256
                })
        }

        $modelDirectory = "$directory/$([string]$component.model.directory)"
        $modelFiles = [System.Collections.Generic.List[object]]::new()
        foreach ($file in @($component.model.files)) {
            $modelFiles.Add((Get-BundleFileRecord -Release $Release -Relative "$modelDirectory/$([string]$file.name)"))
        }
        if ($modelFiles.Count -lt 1) { throw "phonon-manifest.json pins no model files for component '$id'." }

        $catalog = Get-BundleFileRecord -Release $Release -Relative "$directory/$([string]$component.catalog.name)"
        $voicesDirectory = "$directory/$([string]$component.catalog.directory)"
        $voices = [System.Collections.Generic.List[object]]::new()
        foreach ($voice in @($component.catalog.voices)) {
            $record = Get-BundleFileRecord -Release $Release -Relative "$directory/$([string]$voice.filename)"
            $voices.Add([ordered]@{
                    voice_id = [string]$voice.voice_id
                    path     = $record.path
                    bytes    = $record.bytes
                    sha256   = $record.sha256
                })
        }
        if ($voices.Count -lt 1) { throw "phonon-manifest.json pins no voices for component '$id'." }

        # The component's own staged size, summed from the file records above rather than the
        # pin's declared sizes, so the reported per-component disk cost describes what landed.
        $stagedBytes = [long]0
        foreach ($record in $toolRecords) { $stagedBytes += [long]$record.bytes }
        foreach ($record in $libraryRecords) { $stagedBytes += [long]$record.bytes }
        foreach ($record in $modelFiles) { $stagedBytes += [long]$record.bytes }
        $stagedBytes += [long]$catalog.bytes
        foreach ($record in $voices) { $stagedBytes += [long]$record.bytes }

        $records.Add([ordered]@{
                id               = $id
                version          = [string]$component.version
                reported_version = [string]$component.reported_version
                directory        = $directory
                bytes            = $stagedBytes
                tools            = @($toolRecords | Sort-Object -Property path)
                libraries        = @($libraryRecords | Sort-Object -Property path)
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
            })
    }

    return [ordered]@{ components = @($records) }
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
