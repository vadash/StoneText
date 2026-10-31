<#
.SYNOPSIS
    Composes the cuda component, reads its archive, and appends it to the Phonon pin.

.DESCRIPTION
    Loaded first by build/phonon-cuda/PhononCuda.ps1. A component is a pure composition of values
    this repository measured: the archive its workflow published, the executable and DLLs it
    staged, and the model record it read from the Hub. Nothing here downloads, executes, or stages
    a file; build/bundle/phonon installs and publishes whatever the pin lists.

    The cuda component is staged beside the cpu component under runtime/phonon-cuda. Its archive
    is flat: ptts.exe and the CUDA runtime DLLs that executable loads. The DLLs are hashed and
    verified exactly like a tool, but they are never executed, because only tools[] answers
    --version.

    The model section is cloned from the cpu component because both components speak the same
    model; only the weights file differs. The CUDA build loads the safetensors weights, so the
    cpu component's quantized gguf is dropped and the new record takes its place. The voice
    catalog is copied verbatim, because a component's catalog is the same file either way.
#>

<#
.SYNOPSIS
    Copies one pinned record into the ordered shape a component writes: name, sha256, bytes.

.PARAMETER Record
    A record carrying name, sha256, and bytes, from the archive walk or a pin.

.OUTPUT
    An ordered record whose property order is the pin's own.
#>
function ConvertTo-PhononCudaFileRecord {
    param([Parameter(Mandatory)] $Record)

    return [pscustomobject][ordered]@{
        name   = [string]$Record.name
        sha256 = [string]$Record.sha256
        bytes  = [long]$Record.bytes
    }
}

<#
.SYNOPSIS
    Reads one extracted archive root into the tool and library records the pin records.

.PARAMETER Directory
    The extracted archive root, the folder the pin calls archive_root.

.PARAMETER ToolName
    The one executable the archive publishes; the component's only tool.

.OUTPUT
    A record with .tools (one tool record) and .libraries (one record per *.dll at the root,
    sorted by name), each carrying name, sha256, and bytes.
#>
function Get-PhononArchiveRecords {
    param(
        [Parameter(Mandatory)] [string]$Directory,
        [string]$ToolName = 'ptts.exe'
    )

    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
        throw "Phonon cuda archive root is missing: $Directory."
    }
    $toolPath = Join-Path $Directory $ToolName
    if (-not (Test-Path -LiteralPath $toolPath -PathType Leaf)) {
        throw "Phonon cuda archive root $Directory does not carry '$ToolName'."
    }
    $tool = ConvertTo-PhononCudaFileRecord -Record @{
        name   = $ToolName
        sha256 = Get-BuildSha256 -Path $toolPath
        bytes  = [long](Get-Item -LiteralPath $toolPath).Length
    }

    $libraries = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $Directory -Filter '*.dll' -File | Sort-Object -Property Name)) {
        $libraries += ConvertTo-PhononCudaFileRecord -Record @{
            name   = $file.Name
            sha256 = Get-BuildSha256 -Path $file.FullName
            bytes  = [long]$file.Length
        }
    }
    return [pscustomobject]@{
        tools     = @($tool)
        libraries = @($libraries)
    }
}

<#
.SYNOPSIS
    Composes the cuda component from the cpu component, the archive identity, and its records.

.PARAMETER CpuComponent
    The validated cpu component; its model section and catalog are the template, and its staged
    path keeps the two components apart.

.PARAMETER Archive
    The published archive identity: sha256, bytes, archive_root, url, version, and
    reported_version.

.PARAMETER Tools
    The archive's tool records, from Get-PhononArchiveRecords. The archive publishes exactly one.

.PARAMETER Libraries
    The archive's DLL records, from Get-PhononArchiveRecords. They are staged beside the tools.

.PARAMETER ModelFile
    The weights record this component loads, name, sha256, and bytes.

.OUTPUT
    The ordered cuda component: id, version, url, sha256, bytes, archive_root, staged_path, tools,
    libraries, reported_version, model, and catalog.
#>
function New-PhononCudaComponent {
    param(
        [Parameter(Mandatory)] $CpuComponent,
        [Parameter(Mandatory)] $Archive,
        [Parameter(Mandatory)][AllowEmptyCollection()] [object[]]$Tools,
        [Parameter(Mandatory)][AllowEmptyCollection()] [object[]]$Libraries,
        [Parameter(Mandatory)] $ModelFile
    )

    $toolRecords = @($Tools)
    $hasTool = $false
    foreach ($tool in $toolRecords) {
        if ([string]::Equals([string]$tool.name, 'ptts.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
            $hasTool = $true
        }
    }
    if (-not $hasTool) {
        throw "Phonon cuda component lists no 'ptts.exe' tool; archive root '$($Archive.archive_root)' publishes it."
    }
    $toolList = [System.Collections.Generic.List[object]]::new()
    foreach ($tool in $toolRecords) {
        $name = [string]$tool.name
        # The archive this repository builds publishes one executable; any other name describes
        # a different archive than the one the URL and archive_root identify.
        if (-not [string]::Equals($name, 'ptts.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Phonon cuda tools array names '$name'; archive root '$($Archive.archive_root)' ships only 'ptts.exe'."
        }
        $toolList.Add((ConvertTo-PhononCudaFileRecord -Record $tool))
    }

    $libraryRecords = @($Libraries)
    if ($libraryRecords.Count -eq 0) {
        throw 'Phonon cuda component pins no libraries; the executable links its CUDA runtime dynamically.'
    }
    $libraryList = [System.Collections.Generic.List[object]]::new()
    $libraryNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($library in $libraryRecords) {
        $name = [string]$library.name
        foreach ($tool in $toolList) {
            # A library and a tool land in the same staged folder, so a shared name would let one
            # file stand in for the other during staging and verification.
            if ([string]::Equals($name, [string]$tool.name, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Phonon cuda library '$name' collides with the pinned tool '$($tool.name)'."
            }
        }
        if (-not $name.EndsWith('.dll', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Phonon cuda library '$name' does not end in '.dll'; only DLLs are pinned as libraries."
        }
        if (-not $libraryNames.Add($name)) {
            throw "Phonon cuda library '$name' is pinned twice."
        }
        $libraryList.Add((ConvertTo-PhononCudaFileRecord -Record $library))
    }

    $modelFiles = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @($CpuComponent.model.files)) {
        if ([string]$file.name -like '*.gguf') { continue }
        $modelFiles.Add((ConvertTo-PhononCudaFileRecord -Record $file))
    }
    $modelFiles.Add((ConvertTo-PhononCudaFileRecord -Record $ModelFile))
    $files = @($modelFiles | Sort-Object -Property name)
    $weightsNames = @($files | Where-Object {
            [string]$_.name -like '*.gguf' -or [string]$_.name -eq 'model.safetensors'
        } | ForEach-Object { [string]$_.name })
    if ($weightsNames.Count -ne 1) {
        $names = $weightsNames -join ', '
        throw "Phonon cuda model pins $($weightsNames.Count) weights files ($names); exactly one '*.gguf' or 'model.safetensors' must ship."
    }

    $model = [ordered]@{
        repository = [string]$CpuComponent.model.repository
        revision   = [string]$CpuComponent.model.revision
        directory  = [string]$CpuComponent.model.directory
        files      = @($files)
    }
    return [ordered]@{
        id               = 'cuda'
        version          = [string]$Archive.version
        url              = [string]$Archive.url
        sha256           = [string]$Archive.sha256
        bytes            = [long]$Archive.bytes
        archive_root     = [string]$Archive.archive_root
        staged_path      = 'runtime/phonon-cuda'
        tools            = @($toolList)
        libraries        = @($libraryList)
        reported_version = [string]$Archive.reported_version
        model            = $model
        catalog          = $CpuComponent.catalog
    }
}

<#
.SYNOPSIS
    Records the cuda component in the pin: replaces the pinned one, or appends it, then
    re-validates the written file.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Component
    The composed cuda component.

.DESCRIPTION
    A pin holds exactly one cuda component, so recording a second archive replaces the existing
    component in the same position instead of adding a duplicate. A repin follows a new immutable
    release tag, which is what refuses a rerun: the workflow fails on a tag it has already spent
    before it builds anything, so the component written here always describes a distinct archive.
    The written file is read back through Get-PhononPin, the one validator, and restored as it was
    when that validation rejects it.
#>
function Add-PhononCudaComponent {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] $Component
    )

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "Phonon manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    if ([string]$pin.schema_version -ne '3') {
        throw "Phonon manifest $ManifestPath has schema_version '$($pin.schema_version)'; the cuda component is recorded in schema 3."
    }
    $components = [System.Collections.Generic.List[object]]::new()
    $replaced = $false
    foreach ($existing in @($pin.components)) {
        if ([string]$existing.id -ne 'cuda') {
            $components.Add($existing)
            continue
        }
        # Two cuda entries would make the pin ambiguous; the pin carries one archive per mode.
        if ($replaced) {
            throw "Phonon manifest $ManifestPath pins component 'cuda' twice; exactly one is recorded."
        }
        $components.Add($Component)
        $replaced = $true
    }
    if (-not $replaced) {
        $components.Add($Component)
    }

    $document = [ordered]@{
        schema_version = [int]$pin.schema_version
        components     = @($components)
    }
    # LF and no mark, like every other committed record: the pin is compared against the index.
    $json = ($document | ConvertTo-Json -Depth 100) -replace "`r`n", "`n"
    $original = [System.IO.File]::ReadAllBytes($ManifestPath)
    [System.IO.File]::WriteAllText($ManifestPath, $json + "`n", [System.Text.UTF8Encoding]::new($false))
    try {
        Get-PhononPin -ManifestPath $ManifestPath | Out-Null
    } catch {
        [System.IO.File]::WriteAllBytes($ManifestPath, $original)
        throw
    }
}
