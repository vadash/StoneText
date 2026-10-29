<#
.SYNOPSIS
    Loads and validates the one Phonon pin.

.DESCRIPTION
    Loaded first by build/bundle/PhononBundle.ps1. Every check names the offending value, because a
    pin whose shape changed must fail the run with the field and the value in the message, not
    as a cast error three steps later inside a download.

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
#>
function Assert-PhononField {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] $Record,
        [Parameter(Mandatory)] [string]$Field,
        [string]$Prefix
    )

    $property = $Record.PSObject.Properties[$Field]
    if ($null -eq $property -or $null -eq $property.Value) {
        $path = if ($Prefix) { "$Prefix.$Field" } else { $Field }
        throw "Phonon manifest $ManifestPath is missing the required field '$path'."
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
    Loads and validates the one Phonon pin.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.OUTPUT
    The pin record with version, url, sha256, bytes, archive_root, staged_path, tools,
    reported_version, model, and catalog.
#>
function Get-PhononPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "Phonon manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($field in @('version', 'url', 'sha256', 'bytes', 'archive_root', 'staged_path', 'tools',
            'reported_version', 'model', 'catalog')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $pin -Field $field
    }
    if ($pin.schema_version -ne 1) {
        throw "Phonon manifest $ManifestPath has schema_version '$($pin.schema_version)'; expected 1."
    }
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label 'the release archive' -Value ([string]$pin.sha256)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label 'the release archive' -Value $pin.bytes
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field 'staged_path' -Value ([string]$pin.staged_path)
    # archive_root is not a staging path, but it is joined to locate ptts.exe after extraction.
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field 'archive_root' -Value ([string]$pin.archive_root)

    $tools = @($pin.tools)
    if ($tools.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no tools."
    }
    foreach ($tool in $tools) {
        if ([string]$tool.name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid tool name '$($tool.name)'."
        }
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label $tool.name -Value ([string]$tool.sha256)
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label $tool.name -Value $tool.bytes
    }
    # The release publishes one executable. The installer, the verifier and the version probe all
    # read that single entry, so a pin carrying a second tool is refused here instead of being
    # validated now and dropped three steps later.
    if ($tools.Count -ne 1 -or [string]$tools[0].name -ne 'ptts.exe') {
        throw "Phonon manifest $ManifestPath must pin exactly one 'ptts.exe'."
    }
    if ([string]::IsNullOrWhiteSpace([string]$pin.reported_version)) {
        throw "Phonon manifest $ManifestPath carries an empty reported_version."
    }

    foreach ($field in @('repository', 'revision', 'directory', 'files')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $pin.model -Field $field -Prefix 'model'
    }
    Assert-PhononRepository -ManifestPath $ManifestPath -Label 'model' -Record $pin.model
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field 'model.directory' -Value ([string]$pin.model.directory)
    $modelFiles = @($pin.model.files)
    if ($modelFiles.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no model files."
    }
    $modelNames = [System.Collections.Generic.List[string]]::new()
    foreach ($file in $modelFiles) {
        if ([string]$file.name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid model file name '$($file.name)'."
        }
        if ($modelNames.Contains([string]$file.name)) {
            throw "Phonon manifest $ManifestPath pins the model file '$($file.name)' twice."
        }
        $modelNames.Add([string]$file.name)
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label $file.name -Value $file.bytes
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label $file.name -Value ([string]$file.sha256)
    }
    # Only the quantized weights ship, so a second gguf means the pin names a different model.
    if (@($modelNames | Where-Object { $_ -like '*.gguf' }).Count -ne 1) {
        throw "Phonon manifest $ManifestPath must pin exactly one '*.gguf' model file."
    }

    foreach ($field in @('repository', 'revision', 'name', 'directory', 'source_bytes', 'source_sha256',
            'staged_bytes', 'staged_sha256', 'voices')) {
        Assert-PhononField -ManifestPath $ManifestPath -Record $pin.catalog -Field $field -Prefix 'catalog'
    }
    Assert-PhononRepository -ManifestPath $ManifestPath -Label 'catalog' -Record $pin.catalog
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field 'catalog.name' -Value ([string]$pin.catalog.name)
    Assert-PhononRelativePath -ManifestPath $ManifestPath -Field 'catalog.directory' -Value ([string]$pin.catalog.directory)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label 'the upstream catalog' -Value $pin.catalog.source_bytes
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label 'the upstream catalog' -Value ([string]$pin.catalog.source_sha256)
    Assert-PhononByteCount -ManifestPath $ManifestPath -Label 'the staged catalog' -Value $pin.catalog.staged_bytes
    Assert-PhononSha256 -ManifestPath $ManifestPath -Label 'the staged catalog' -Value ([string]$pin.catalog.staged_sha256)
    $voices = @($pin.catalog.voices)
    if ($voices.Count -eq 0) {
        throw "Phonon manifest $ManifestPath lists no voices."
    }
    $voiceIds = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($voice in $voices) {
        $voiceId = [string]$voice.voice_id
        if ($voiceId -notmatch '^[A-Za-z0-9_-]+$') {
            throw "Phonon manifest $ManifestPath carries an invalid voice id '$voiceId'."
        }
        if (-not $voiceIds.Add($voiceId)) {
            throw "Phonon manifest $ManifestPath pins the voice '$voiceId' twice."
        }
        # The catalog line ships the upstream relative path, so the directory prefix is part of
        # the contract every consumer resolves against the catalog's own directory.
        $expected = [string]$pin.catalog.directory + '/' + $voiceId + '.safetensors'
        if ([string]$voice.filename -ne $expected) {
            throw "Phonon manifest $ManifestPath pins the voice '$voiceId' as '$($voice.filename)'; expected '$expected'."
        }
        Assert-PhononByteCount -ManifestPath $ManifestPath -Label "voice $voiceId" -Value $voice.bytes
        Assert-PhononSha256 -ManifestPath $ManifestPath -Label "voice $voiceId" -Value ([string]$voice.sha256)
    }
    return $pin
}
