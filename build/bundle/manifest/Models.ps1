<#
.SYNOPSIS
    The model record builders: checkpoints, Hugging Face snapshots and the spaCy pipeline, plus the
    guard that compares the worker manifest's own spaCy hash with the pin table.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Sections.ps1. BookNLP checkpoints and the spaCy pipeline
    come from the worker manifest's own paths; the Hugging Face section walks the shipped hub cache and
    records each repository's ref, resolved commit and snapshot files. Get-BundleModelsSection unites
    the three under the manifest's models key.
#>

# The BookNLP checkpoints: every model file the worker manifest pins under models/booknlp,
# re-hashed from the release. Nothing else may live there.
function Get-BundleCheckpointSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $checkpoints = [System.Collections.Generic.List[object]]::new()
    $recorded = [System.Collections.Generic.List[string]]::new()
    foreach ($property in @($WorkerManifest.models.PSObject.Properties)) {
        $entry = $property.Value
        $relative = [string]$entry.path
        if (-not $relative.StartsWith('models/booknlp/', [System.StringComparison]::Ordinal)) { continue }
        $record = Get-BundleFileRecord -Release $Release -Relative $relative
        $checkpoints.Add([ordered]@{
                name   = [System.IO.Path]::GetFileName($relative)
                path   = $record.path
                bytes  = $record.bytes
                sha256 = $record.sha256
            })
        $recorded.Add($relative)
    }
    if ($checkpoints.Count -lt 1) { throw 'worker-manifest.json pins no BookNLP checkpoints.' }

    # A checkpoint the manifest does not pin is an unpinned model, which is exactly the drift
    # this record exists to catch.
    $root = Get-BundleFullPath -Release $Release -Relative 'models/booknlp'
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the release ships no models/booknlp folder: $root" }
    $onDisk = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
            Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label 'models/booknlp' -Recorded @($recorded) -OnDisk $onDisk
    return @($checkpoints | Sort-Object -Property path)
}

# Each pinned Hugging Face repository as it sits on disk: the ref, the commit it resolves to,
# and every snapshot file hashed. The ref file is the offline-resolution contract, so it is
# recorded and cross-checked against the snapshot directory it points at.
function Get-BundleHuggingFaceSection {
    param([Parameter(Mandatory)] [string]$Release)

    $hubRelative = 'models/huggingface/hub'
    $hub = Get-BundleFullPath -Release $Release -Relative $hubRelative
    if (-not (Test-Path -LiteralPath $hub -PathType Container)) { throw "the release ships no Hugging Face cache: $hubRelative" }
    $repos = [System.Collections.Generic.List[object]]::new()
    foreach ($repoDir in @(Get-ChildItem -LiteralPath $hub -Directory -Force | Sort-Object -Property Name)) {
        $leaf = $repoDir.Name -replace '^models--', ''
        $repo = $leaf -replace '--', '/'
        $refsPath = "$hubRelative/$($repoDir.Name)/refs/main"
        $refsFull = Get-BundleFullPath -Release $Release -Relative $refsPath
        if (-not (Test-Path -LiteralPath $refsFull -PathType Leaf)) {
            throw "Hugging Face repository $repo ships no refs/main at $refsPath; offline resolution cannot pick a commit."
        }
        $commit = ([System.IO.File]::ReadAllText($refsFull)).Trim()
        if (-not $commit) { throw "Hugging Face repository $repo has an empty ref: $refsPath" }
        $snapshotRelative = "$hubRelative/$($repoDir.Name)/snapshots/$commit"
        $snapshotFull = Get-BundleFullPath -Release $Release -Relative $snapshotRelative
        if (-not (Test-Path -LiteralPath $snapshotFull -PathType Container)) {
            throw "Hugging Face repository $repo refs commit $commit, but $snapshotRelative does not exist."
        }
        $files = [System.Collections.Generic.List[object]]::new()
        foreach ($file in @(Get-ChildItem -LiteralPath $snapshotFull -Recurse -File -Force | Sort-Object -Property FullName)) {
            $record = Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)
            $files.Add([ordered]@{
                    path   = $record.path
                    name   = $file.Name
                    bytes  = $record.bytes
                    sha256 = $record.sha256
                })
        }
        if ($files.Count -lt 1) { throw "Hugging Face snapshot $snapshotRelative is empty." }
        $repos.Add([ordered]@{
                repo      = [string]$repo
                commit    = [string]$commit
                refs_path = $refsPath
                snapshot  = $snapshotRelative
                files     = @($files)
            })
    }
    if ($repos.Count -lt 1) { throw "the Hugging Face cache ships no repositories: $hubRelative" }
    return @($repos)
}

# The spaCy pipeline as it sits on disk, plus the config.cfg the loader reads.
function Get-BundleSpacySection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $relative = [string]$WorkerManifest.spacyModel.path
    if (-not $relative) { throw 'worker-manifest.json records no spaCy pipeline path.' }
    $root = Get-BundleFullPath -Release $Release -Relative $relative
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the spaCy pipeline is missing: $relative" }
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | Sort-Object -Property FullName)
    $total = [long]0
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($file in $files) {
        $total += [long]$file.Length
        # Counting files is not proof: a pipeline whose component bytes were swapped is still
        # the right size. Every file is hashed, so the model is pinned, not merely measured.
        $record = Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)
        $records.Add([ordered]@{
                path   = $record.path
                bytes  = $record.bytes
                sha256 = $record.sha256
            })
    }
    $configRelative = "$relative/config.cfg"
    $config = Get-BundleFileRecord -Release $Release -Relative $configRelative
    return [ordered]@{
        name          = [string]$WorkerManifest.spacyModel.name
        path          = $relative
        file_count    = $files.Count
        total_bytes   = $total
        config_path   = $configRelative
        config_bytes  = $config.bytes
        config_sha256 = $config.sha256
        files         = @($records)
    }
}

# The manifest's own spaCy hash is compared with the pin table. The `pins` array cannot see a
# wrong top-level value: every hash there is computed from the staged file bytes at write time,
# so the staged pipeline can be pinned correctly while spacyModel.sha256 says something else.
function Assert-WorkerManifestSpacyPin {
    param([Parameter(Mandatory)] $WorkerManifest, [Parameter(Mandatory)] $Pins)

    $spacy = $WorkerManifest.spacyModel
    if ($null -eq $spacy) { throw 'worker-manifest.json records no spaCy model.' }
    $wheel = [string]$spacy.wheel
    if (-not $wheel) { throw 'worker-manifest.json records no spaCy wheel name.' }
    if (-not $Pins.Contains($wheel)) {
        throw "worker-manifest.json records the spaCy wheel $wheel, the pin table does not declare it."
    }
    $recorded = [string]$spacy.sha256
    $pinned = [string]$Pins[$wheel].sha256
    if ($recorded -ne $pinned) {
        throw "worker-manifest.json records sha256 $recorded for $wheel, the pin table records $pinned."
    }
}

function Get-BundleModelsSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    return [ordered]@{
        checkpoints = @(Get-BundleCheckpointSection -Release $Release -WorkerManifest $WorkerManifest)
        huggingface = @(Get-BundleHuggingFaceSection -Release $Release)
        spacy       = Get-BundleSpacySection -Release $Release -WorkerManifest $WorkerManifest
    }
}
