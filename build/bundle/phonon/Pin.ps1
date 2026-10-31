<#
.SYNOPSIS
    Loads and validates the Phonon component pin.

.DESCRIPTION
    Loaded first by build/bundle/PhononBundle.ps1. Every check names the offending value and the
    component it belongs to, because a pin whose shape changed must fail the run with the field
    and the value in the message, not as a cast error three steps later inside a download.

    The pin is a list of components. Each component owns its archive, its staged path, its tools,
    its libraries, its model set and its voice catalog, and a component is a whole staged folder.
    The CPU component stages at runtime/phonon and the CUDA component at runtime/phonon-cuda, as
    siblings: a staged path is whole and independent, never nested under another one. The staged
    tree walk in Assert-PhononStage alone tolerates a strictly-nested path, by skipping the files
    under it, and that is a verifier tolerance rather than a pinned layout. Two components may
    not share one staged path exactly.

    A relative pin path is judged in both directions: an absolute path and any '..' segment are
    refusals, because every one of these values later joins a staging path.
#>

<#
.SYNOPSIS
    Refuses a value that is not a relative path inside the staged tree.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Field
    The manifest field being judged, so the message names the field rather than a position.

.PARAMETER Value
    The relative path value.
#>
function Assert-PhononRelativePath {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Field,
        [Parameter(Mandatory)][AllowEmptyString()] [string]$Value
    )

    if ([string]::IsNullOrWhiteSpace($Value)) {
        throw "Phonon manifest $ManifestPath carries an empty $Field."
    }
    if ([System.IO.Path]::IsPathRooted($Value)) {
        throw "Phonon manifest $ManifestPath carries an unsafe $Field '$Value': an absolute path is not allowed."
    }
    foreach ($segment in ($Value -split '[\\/]')) {
        if ($segment -eq '..') {
            throw "Phonon manifest $ManifestPath carries an unsafe $Field '$Value': '..' is not allowed."
        }
    }
}

<#
.SYNOPSIS
    Refuses a record that lacks a required field, naming the dotted path to it.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Record
    The object to read the field from.

.PARAMETER Field
    The field name on the record.

.PARAMETER Prefix
    The dotted section the record came from ('model'), so the failure names the manifest path.

.PARAMETER Label
    The component the record belongs to, so a missing field names it too.
#>
function Assert-PhononField {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] $Record,
        [Parameter(Mandatory)] [string]$Field,
        [string]$Prefix,
        [string]$Label
    )

    $property = $Record.PSObject.Properties[$Field]
    if ($null -eq $property -or $null -eq $property.Value) {
        $path = if ($Prefix) { "$Prefix.$Field" } else { $Field }
        $where = if ($Label) { " on $Label" } else { '' }
        throw "Phonon manifest $ManifestPath is missing the required field '$path'$where."
    }
}

<#
.SYNOPSIS
    Refuses a SHA-256 that is not 64 lowercase hex characters.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Label
    What the hash belongs to, so the message says which value is wrong.

.PARAMETER Value
    The recorded hash.
#>
function Assert-PhononSha256 {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Label,
        [Parameter(Mandatory)][AllowEmptyString()] [string]$Value
    )

    if ($Value -notmatch '^[0-9a-f]{64}$') {
        throw "Phonon manifest $ManifestPath carries an invalid sha256 '$Value' for $Label."
    }
}

<#
.SYNOPSIS
    Refuses a byte count that is not a positive integer.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Label
    What the count belongs to, so the message says which value is wrong.

.PARAMETER Value
    The recorded count.
#>
function Assert-PhononByteCount {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Label,
        [Parameter(Mandatory)][AllowNull()] $Value
    )

    $count = 0L
    if (-not [long]::TryParse([string]$Value, [ref]$count) -or $count -le 0) {
        throw "Phonon manifest $ManifestPath carries an invalid byte count '$Value' for $Label."
    }
}

<#
.SYNOPSIS
    Refuses a repository/revision pair that cannot address a Hugging Face snapshot.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Label
    The manifest section ('model' or 'catalog'), for the failure text.

.PARAMETER Record
    The section holding repository and revision.
#>
function Assert-PhononRepository {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Label,
        [Parameter(Mandatory)] $Record
    )

    if ([string]$Record.repository -notmatch '^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$') {
        throw "Phonon manifest $ManifestPath carries an invalid $Label repository '$($Record.repository)'."
    }
    if ([string]$Record.revision -notmatch '^[0-9a-f]{40}$') {
        throw "Phonon manifest $ManifestPath carries an invalid $Label revision '$($Record.revision)'."
    }
}

<#
.SYNOPSIS
    Validates one component's archive, staged path, tools, libraries, model and catalog.

.PARAMETER ManifestPath
    The pin file, for the failure text.

.PARAMETER Component
    The component record.

.PARAMETER Label
    The component label, "component '<id>'", prefixed to every failure.
#>
function Assert-PhononComponent {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] $Component,
        [Parameter(Mandatory)] [string]$Label
    )

    foreach ($field in @('version', 'url', 'sha256', 'bytes', 'archive_root', 'staged_path', 'tools',
            'libraries', 'reported_version', 'model', 'catalog')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $Component -Field $field -Label $Label
    }
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label release archive" -Value ([string]$Component.sha256)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label release archive" -Value $Component.bytes
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field "$Label staged_path" -Value ([string]$Component.staged_path)
    # archive_root is not a staging path, but it is joined to locate each tool after extraction.
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field "$Label archive_root" -Value ([string]$Component.archive_root)

    $tools = @($Component.tools)
    if ($tools.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no tools for $Label."
    }
    $toolNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($tool in $tools) {
        $name = [string]$tool.name
        if ($name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid tool name '$name' for $Label."
        }
        if (-not $toolNames.Add($name)) {
            throw "Phonon manifest $ManifestPath pins the tool '$name' twice for $Label."
        }
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label tool '$name'" -Value ([string]$tool.sha256)
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label tool '$name'" -Value $tool.bytes
    }
    $libraries = @($Component.libraries)
    $libraryNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($library in $libraries) {
        $name = [string]$library.name
        if ($name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid library name '$name' for $Label."
        }
        if (-not $libraryNames.Add($name)) {
            throw "Phonon manifest $ManifestPath pins the library '$name' twice for $Label."
        }
        # A library and a tool share the component's staged folder, so one name cannot be both.
        if ($toolNames.Contains($name)) {
            throw "Phonon manifest $ManifestPath names '$name' as both a tool and a library for $Label."
        }
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label library '$name'" -Value ([string]$library.sha256)
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label library '$name'" -Value $library.bytes
    }
    if ([string]::IsNullOrWhiteSpace([string]$Component.reported_version)) {
        throw "Phonon manifest $ManifestPath carries an empty reported_version for $Label."
    }

    foreach ($field in @('repository', 'revision', 'directory', 'files')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $Component.model -Field $field `
            -Prefix 'model' -Label $Label
    }
    Assert-PhononRepository -ManifestPath $ManifestPath -Label "$Label model" -Record $Component.model
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field "$Label model.directory" `
        -Value ([string]$Component.model.directory)
    $modelFiles = @($Component.model.files)
    if ($modelFiles.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no model files for $Label."
    }
    $modelNames = [System.Collections.Generic.List[string]]::new()
    foreach ($file in $modelFiles) {
        if ([string]$file.name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid model file name '$($file.name)' for $Label."
        }
        if ($modelNames.Contains([string]$file.name)) {
            throw "Phonon manifest $ManifestPath pins the model file '$($file.name)' twice for $Label."
        }
        $modelNames.Add([string]$file.name)
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label model file '$($file.name)'" -Value $file.bytes
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label model file '$($file.name)'" -Value ([string]$file.sha256)
    }
    # Exactly one weights file ships, named '*.gguf' or exactly 'model.safetensors'. Every other
    # safetensors is a voice or tokenizer artifact, so it is not counted here.
    $weights = @($modelNames | Where-Object { $_ -like '*.gguf' -or $_ -eq 'model.safetensors' })
    if ($weights.Count -ne 1) {
        throw ("Phonon manifest $ManifestPath must pin exactly one weights file " +
            "('*.gguf' or 'model.safetensors') for $Label.")
    }

    foreach ($field in @('repository', 'revision', 'name', 'directory', 'source_bytes', 'source_sha256',
            'staged_bytes', 'staged_sha256', 'voices')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $Component.catalog -Field $field `
            -Prefix 'catalog' -Label $Label
    }
    Assert-PhononRepository -ManifestPath $ManifestPath -Label "$Label catalog" -Record $Component.catalog
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field "$Label catalog.name" `
        -Value ([string]$Component.catalog.name)
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field "$Label catalog.directory" `
        -Value ([string]$Component.catalog.directory)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label upstream catalog" -Value $Component.catalog.source_bytes
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label upstream catalog" -Value ([string]$Component.catalog.source_sha256)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label staged catalog" -Value $Component.catalog.staged_bytes
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label staged catalog" -Value ([string]$Component.catalog.staged_sha256)
    $voices = @($Component.catalog.voices)
    if ($voices.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no voices for $Label."
    }
    $voiceIds = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($voice in $voices) {
        $voiceId = [string]$voice.voice_id
        if ($voiceId -notmatch '^[A-Za-z0-9_-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid voice id '$voiceId' for $Label."
        }
        if (-not $voiceIds.Add($voiceId)) {
            throw "Phonon manifest $ManifestPath pins the voice '$voiceId' twice for $Label."
        }
        # The catalog line ships the upstream relative path, so the directory prefix is part of
        # the contract every consumer resolves against the catalog's own directory.
        $expected = [string]$Component.catalog.directory + '/' + $voiceId + '.safetensors'
        if ([string]$voice.filename -ne $expected) {
            throw "Phonon manifest $ManifestPath pins the voice '$voiceId' as '$($voice.filename)' for $Label; expected '$expected'."
        }
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label "$Label voice $voiceId" -Value $voice.bytes
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label "$Label voice $voiceId" -Value ([string]$voice.sha256)
    }
}

<#
.SYNOPSIS
    Loads and validates the Phonon component pin.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.OUTPUT
    The root pin record. Its .components array carries one validated component per staged folder,
    each with id, version, url, sha256, bytes, archive_root, staged_path, tools, libraries,
    reported_version, model, and catalog.
#>
function Get-PhononPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "Phonon manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($field in @('schema_version', 'components')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $pin -Field $field
    }
    if ($pin.schema_version -ne 3) {
        throw "Phonon manifest $ManifestPath has schema_version '$($pin.schema_version)'; expected 3."
    }
    $components = @($pin.components)
    if ($components.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no components."
    }

    $componentIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $stagedPaths = [System.Collections.Generic.List[object]]::new()
    foreach ($component in $components) {
        $id = [string]$component.id
        if ($id -notmatch '^[a-z0-9][a-z0-9-]*$') {
            throw "Phonon manifest $ManifestPath carries an invalid component id '$id'."
        }
        if (-not $componentIds.Add($id)) {
            throw "Phonon manifest $ManifestPath pins the component '$id' twice."
        }
        $label = "component '$id'"
        Assert-PhononComponent -ManifestPath $ManifestPath -Component $component -Label $label

        $staged = (([string]$component.staged_path) -replace '\\', '/').TrimEnd('/')
        foreach ($entry in $stagedPaths) {
            if ([string]::Equals($entry.path, $staged, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Phonon manifest $ManifestPath pins the staged_path '$staged' for both component '$($entry.id)' and component '$id'."
            }
        }
        $stagedPaths.Add([pscustomobject]@{ id = $id; path = $staged })
    }
    return $pin
}
