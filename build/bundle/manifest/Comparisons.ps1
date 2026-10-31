<#
.SYNOPSIS
    The record-versus-disk comparisons for packages, patches, models, FFmpeg, Phonon, totals and the
    app.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Write.ps1 and ahead of Assertions.ps1, which calls every
    function here. Each one re-hashes what the manifest records and compares recorded sets against the
    release both ways, so a file that vanished or appeared is named by path rather than surfacing as a
    byte-count drift.
#>

# Every vendored distribution: the recorded RECORD hash and size must equal the file on disk,
# and the whole packages root is verified against its RECORDs in one pass. Recorded sets are
# compared both ways, so a package that vanished or appeared is named.
function Assert-BundlePackages {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $sections = $Manifest.packages
    if ($null -eq $sections) { throw 'the bundle manifest records no vendored packages.' }
    foreach ($property in @($sections.PSObject.Properties)) {
        $runtime = $property.Name
        $packages = @($property.Value)
        if ($packages.Count -lt 1) { throw "the bundle manifest records no packages for the $runtime runtime." }
        $packagesRoot = Get-BundleFullPath -Release $Release -Relative "runtime/$runtime/packages"
        if (-not (Test-Path -LiteralPath $packagesRoot -PathType Container)) {
            throw "the $runtime vendored packages root is missing: runtime/$runtime/packages"
        }
        foreach ($package in $packages) {
            $recordFull = Get-BundleFullPath -Release $Release -Relative ([string]$package.record_path)
            if (-not (Test-Path -LiteralPath $recordFull -PathType Leaf)) {
                throw "vendored distribution $($package.name) $($package.version) is missing its RECORD: $($package.record_path)"
            }
            $length = [long](Get-Item -LiteralPath $recordFull).Length
            if ($length -ne [long]$package.record_bytes) {
                throw "vendored distribution $($package.name) $($package.version) RECORD $($package.record_path) is $length bytes, the bundle manifest records $($package.record_bytes)."
            }
            $actual = Get-BuildSha256 $recordFull
            if ($actual -ne [string]$package.record_sha256) {
                throw "vendored distribution $($package.name) $($package.version) RECORD $($package.record_path) has sha256 $actual, the bundle manifest records $($package.record_sha256)."
            }
        }

        # Verified before the set compare so a corrupt tree is named by path first.
        $prefix = "runtime/$runtime/packages/"
        $patchedRelative = @($Manifest.patches | ForEach-Object { $_.targets } | ForEach-Object { [string]$_.path } |
                Where-Object { $_.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) } |
                ForEach-Object { $_.Substring($prefix.Length) })
        Test-PackageRecordTree -PackagesRoot $packagesRoot -PatchedRelative $patchedRelative

        # One predicate for both directions: every dist-info on disk is recorded, accounted for
        # by a recorded distribution or by a recorded patch target's own package.
        $recordedDirs = @($packages | ForEach-Object { Get-BundlePathLeaf ([string]$_.path) })
        $onDiskDirs = @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Force -Filter '*.dist-info' |
                ForEach-Object { $_.Name } | Sort-Object)
        Assert-BundleSet -Label "$runtime vendored distributions" -Recorded @($recordedDirs | Sort-Object -Unique) -OnDisk $onDiskDirs
    }
}

# The owned patch targets re-verified from disk: these files are where pinned BookNLP and edge
# behaviour lives, so a re-vendored package that overwrote them must fail here.
function Assert-BundlePatches {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $patches = @($Manifest.patches)
    if ($patches.Count -lt 1) { throw 'the bundle manifest records no owned patches.' }
    foreach ($patch in $patches) {
        $targets = @($patch.targets)
        if ($targets.Count -lt 1) { throw "the bundle manifest records owned patch $($patch.source) with no targets." }
        foreach ($target in $targets) {
            Assert-BundleFileRecord -Release $Release -Record $target -Label "owned patch target ($($patch.source))" | Out-Null
        }
    }
}

# The models: every checkpoint, every tokenizer snapshot file and the spaCy pipeline, each
# re-hashed, plus the on-disk sets compared to catch an undocumented model drop.
function Assert-BundleModels {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $models = $Manifest.models
    if ($null -eq $models) { throw 'the bundle manifest records no models.' }

    $checkpoints = @($models.checkpoints)
    if ($checkpoints.Count -lt 1) { throw 'the bundle manifest records no BookNLP checkpoints.' }
    foreach ($checkpoint in $checkpoints) {
        Assert-BundleFileRecord -Release $Release -Record $checkpoint -Label 'model checkpoint' | Out-Null
    }
    $root = Get-BundleFullPath -Release $Release -Relative 'models/booknlp'
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the release ships no models/booknlp folder: $root" }
    $onDisk = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
            Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label 'models/booknlp' -Recorded @($checkpoints | ForEach-Object { [string]$_.path }) -OnDisk $onDisk

    $repos = @($models.huggingface)
    if ($repos.Count -lt 1) { throw 'the bundle manifest records no Hugging Face repositories.' }
    foreach ($repo in $repos) {
        $refsFull = Get-BundleFullPath -Release $Release -Relative ([string]$repo.refs_path)
        if (-not (Test-Path -LiteralPath $refsFull -PathType Leaf)) {
            throw "Hugging Face repository $($repo.repo) ref is missing: $($repo.refs_path)"
        }
        $commit = ([System.IO.File]::ReadAllText($refsFull)).Trim()
        if ($commit -ne [string]$repo.commit) {
            throw "Hugging Face repository $($repo.repo) ref $($repo.refs_path) points at $commit, the bundle manifest records $($repo.commit)."
        }
        $files = @($repo.files)
        if ($files.Count -lt 1) { throw "Hugging Face repository $($repo.repo) records no files." }
        foreach ($file in $files) {
            Assert-BundleFileRecord -Release $Release -Record $file -Label "Hugging Face file ($($repo.repo))" | Out-Null
        }
        $snapshotRelative = if ($repo.snapshot) { [string]$repo.snapshot } else { (Split-Path -Parent ([string]$repo.refs_path)) -replace '/refs$', "/snapshots/$commit" }
        $snapshotFull = Get-BundleFullPath -Release $Release -Relative $snapshotRelative
        if (-not (Test-Path -LiteralPath $snapshotFull -PathType Container)) {
            throw "Hugging Face snapshot is missing: $snapshotRelative"
        }
        $onDisk = @(Get-ChildItem -LiteralPath $snapshotFull -Recurse -File -Force | ForEach-Object {
                Get-BundleRelativePath -Release $Release -Full $_.FullName })
        Assert-BundleSet -Label "Hugging Face snapshot $snapshotRelative" -Recorded @($files | ForEach-Object { [string]$_.path }) -OnDisk $onDisk
    }

    $spacy = $models.spacy
    if ($null -eq $spacy) { throw 'the bundle manifest records no spaCy pipeline.' }
    $spacyRoot = Get-BundleFullPath -Release $Release -Relative ([string]$spacy.path)
    if (-not (Test-Path -LiteralPath $spacyRoot -PathType Container)) { throw "the spaCy pipeline is missing: $($spacy.path)" }
    $spacyFiles = @(Get-ChildItem -LiteralPath $spacyRoot -Recurse -File -Force)
    if ($spacyFiles.Count -ne [int]$spacy.file_count) {
        throw "the spaCy pipeline $($spacy.path) carries $($spacyFiles.Count) files, the bundle manifest records $($spacy.file_count)."
    }
    $total = [long]0
    foreach ($file in $spacyFiles) { $total += [long]$file.Length }
    if ($total -ne [long]$spacy.total_bytes) {
        throw "the spaCy pipeline $($spacy.path) is $total bytes, the bundle manifest records $($spacy.total_bytes)."
    }
    $recordedFiles = @($spacy.files)
    if ($recordedFiles.Count -lt 1) { throw "the bundle manifest records no per-file hashes for the spaCy pipeline $($spacy.path)." }
    foreach ($record in $recordedFiles) {
        Assert-BundleFileRecord -Release $Release -Record $record -Label 'spaCy pipeline file' | Out-Null
    }
    $onDisk = @($spacyFiles | ForEach-Object { Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label "spaCy pipeline $($spacy.path)" -Recorded @($recordedFiles | ForEach-Object { [string]$_.path }) -OnDisk $onDisk
    $configFull = Get-BundleFullPath -Release $Release -Relative ([string]$spacy.config_path)
    if (-not (Test-Path -LiteralPath $configFull -PathType Leaf)) { throw "the spaCy pipeline config is missing: $($spacy.config_path)" }
    $configSha = Get-BuildSha256 $configFull
    if ($configSha -ne [string]$spacy.config_sha256) {
        throw "the spaCy pipeline config $($spacy.config_path) has sha256 $configSha, the bundle manifest records $($spacy.config_sha256)."
    }
}

# The FFmpeg pair re-hashed where it ships, the libopus requirement still declared, and the
# absence of ffplay proven again from disk.
function Assert-BundleFfmpeg {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $ffmpeg = $Manifest.ffmpeg
    if ($null -eq $ffmpeg) { throw 'the bundle manifest records no FFmpeg tools.' }
    $tools = @($ffmpeg.tools)
    if ($tools.Count -lt 1) { throw 'the bundle manifest records no FFmpeg tools.' }
    if ($ffmpeg.libopus_required -ne $true) {
        throw "the bundle manifest does not record the libopus requirement (required_encoder '$($ffmpeg.required_encoder)')."
    }
    foreach ($tool in $tools) {
        Assert-BundleFileRecord -Release $Release -Record $tool -Label 'FFmpeg tool' | Out-Null
    }
    $directory = [string]$ffmpeg.directory
    $ffplay = Get-BundleFullPath -Release $Release -Relative "$directory/ffplay.exe"
    if (Test-Path -LiteralPath $ffplay) {
        throw "the bundle ships ffplay.exe at $directory/ffplay.exe; only ffmpeg and ffprobe belong in the bundle."
    }
    $onDisk = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $directory) -File -Force |
            ForEach-Object { $_.Name })
    Assert-BundleSet -Label "FFmpeg directory $directory" -Recorded @($tools | ForEach-Object { [string]$_.name }) -OnDisk @($onDisk | Sort-Object)
}

# Every staged Phonon component re-hashed where it ships: each tool and library, every model file,
# the catalog and each voice tensor it names, plus the directory sets and the exact path each
# tool and library is recorded at. The component's recorded byte total is re-summed from its own
# file records. A component that lost a tool, a library, or gained a file fails here by name, and
# so does a total that disagrees with them.
function Assert-BundlePhonon {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $phonon = $Manifest.phonon
    if ($null -eq $phonon) {
        throw 'the bundle manifest records no Phonon components; re-publish the bundle manifest.'
    }
    $components = @($phonon.components)
    if ($components.Count -lt 1) {
        throw 'the bundle manifest records no Phonon components; re-publish the bundle manifest.'
    }
    $ids = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $directories = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($component in $components) {
        $id = [string]$component.id
        if ([string]::IsNullOrWhiteSpace($id)) {
            throw 'the bundle manifest records a Phonon component with no id; re-publish the bundle manifest.'
        }
        $label = "Phonon component '$id'"
        if (-not $ids.Add($id)) { throw "the bundle manifest records the Phonon component '$id' twice." }
        if ([string]::IsNullOrWhiteSpace([string]$component.version)) {
            throw "$label records no version."
        }
        if ([string]::IsNullOrWhiteSpace([string]$component.reported_version)) {
            throw "$label records no reported_version."
        }
        $directory = [string]$component.directory
        if ([string]::IsNullOrWhiteSpace($directory)) { throw "$label records no directory." }
        if (-not $directories.Add($directory)) {
            throw "the bundle manifest records the Phonon staged directory $directory for more than one component."
        }

        $tools = @($component.tools)
        if ($tools.Count -lt 1) { throw "$label records no tools." }
        $toolNames = [System.Collections.Generic.List[string]]::new()
        foreach ($tool in $tools) {
            $name = [string]$tool.name
            if ([string]::IsNullOrWhiteSpace($name)) { throw "$label records a tool with no name." }
            $expectedPath = "$directory/$name"
            if ([string]$tool.path -ne $expectedPath) {
                throw "$label records the tool $name at $($tool.path); the stage puts it at $expectedPath."
            }
            Assert-BundleFileRecord -Release $Release -Record $tool -Label "$label tool '$name'" | Out-Null
            $toolNames.Add($name)
        }

        # Libraries sit in the same folder as the tools but are never executed: each is a file
        # record on disk, and its path is exactly the name the pin put there.
        $libraryNames = [System.Collections.Generic.List[string]]::new()
        foreach ($library in @($component.libraries)) {
            $name = [string]$library.name
            if ([string]::IsNullOrWhiteSpace($name)) { throw "$label records a library with no name." }
            if ($toolNames -contains $name) {
                throw "$label records $name as both a tool and a library; they cannot share $directory/$name."
            }
            $expectedPath = "$directory/$name"
            if ([string]$library.path -ne $expectedPath) {
                throw "$label records the library $name at $($library.path); the stage puts it at $expectedPath."
            }
            Assert-BundleFileRecord -Release $Release -Record $library -Label "$label library '$name'" | Out-Null
            $libraryNames.Add($name)
        }

        $model = $component.model
        if ($null -eq $model) { throw "$label records no model." }
        $modelDirectory = [string]$model.directory
        if ([string]::IsNullOrWhiteSpace($modelDirectory)) { throw "$label records no model directory." }
        $modelFiles = @($model.files)
        if ($modelFiles.Count -lt 1) { throw "$label records no model files." }
        foreach ($file in $modelFiles) {
            Assert-BundleFileRecord -Release $Release -Record $file -Label "$label model file" | Out-Null
        }
        $onDiskModel = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $modelDirectory) -File -Force |
                ForEach-Object { $_.Name })
        $recordedModel = @($modelFiles | ForEach-Object { [System.IO.Path]::GetFileName([string]$_.path) })
        Assert-BundleSet -Label "$label model directory $modelDirectory" -Recorded $recordedModel -OnDisk @($onDiskModel | Sort-Object)

        $catalog = $component.catalog
        if ($null -eq $catalog) { throw "$label records no catalog." }
        Assert-BundleFileRecord -Release $Release -Record $catalog -Label "$label catalog" | Out-Null
        $voices = @($catalog.voices)
        if ($voices.Count -lt 1) { throw "$label records no voices." }
        $voiceNames = [System.Collections.Generic.List[string]]::new()
        foreach ($voice in $voices) {
            if ([string]::IsNullOrWhiteSpace([string]$voice.voice_id)) {
                throw "$label records a voice at $($voice.path) with no voice_id."
            }
            Assert-BundleFileRecord -Release $Release -Record $voice -Label "$label voice '$($voice.voice_id)'" | Out-Null
            $voiceNames.Add([System.IO.Path]::GetFileName([string]$voice.path))
        }
        $voicesDirectory = [string]$catalog.directory
        if ([string]::IsNullOrWhiteSpace($voicesDirectory)) {
            throw "$label records no voices directory."
        }
        $onDiskVoices = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $voicesDirectory) -File -Force |
                ForEach-Object { $_.Name })
        Assert-BundleSet -Label "$label voices directory $voicesDirectory" -Recorded @($voiceNames) -OnDisk @($onDiskVoices | Sort-Object)

        # The recorded total must equal this component's own file records: a hand-edited or
        # drifted total becomes a named refusal here instead of a tree-total drift elsewhere.
        $stagedRecords = @($tools) + @($component.libraries) + @($modelFiles) + @($voices)
        $summedBytes = [long]$catalog.bytes
        foreach ($record in $stagedRecords) { $summedBytes += [long]$record.bytes }
        if ([long]$component.bytes -ne $summedBytes) {
            throw "$label records $([long]$component.bytes) staged bytes; its own file records sum to $summedBytes."
        }

        # The component directory itself carries only the tools, the libraries and the catalog
        # file: anything else is a file no pin lists, and a tool or library that vanished is
        # named here too.
        $directFiles = [System.Collections.Generic.List[string]]::new()
        foreach ($name in $toolNames) { $directFiles.Add($name) }
        foreach ($name in $libraryNames) { $directFiles.Add($name) }
        $directFiles.Add([System.IO.Path]::GetFileName([string]$catalog.path))
        $onDiskDirect = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $directory) -File -Force |
                ForEach-Object { $_.Name })
        Assert-BundleSet -Label "$label directory $directory" -Recorded @($directFiles) -OnDisk @($onDiskDirect | Sort-Object)
    }
}

# The recorded tree totals must equal a fresh walk: this is the one check that catches drift
# anywhere, including files no other section names.
function Assert-BundleTotals {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $bundle = $Manifest.bundle
    if ($null -eq $bundle) { throw 'the bundle manifest records no bundle totals.' }
    $fresh = Get-BundleTotals -Release $Release
    if ([long]$bundle.total_bytes -ne [long]$fresh.total_bytes) {
        throw "the release is $($fresh.total_bytes) bytes, the bundle manifest records $($bundle.total_bytes); the shipped tree changed after the manifest was written."
    }
    if ([int]$bundle.total_files -ne [int]$fresh.total_files) {
        throw "the release holds $($fresh.total_files) files, the bundle manifest records $($bundle.total_files)."
    }
    foreach ($area in @('runtime', 'models', 'workers', 'app')) {
        $recorded = $bundle.areas.$area
        $actual = $fresh.areas.$area
        if ([long]$recorded.bytes -ne [long]$actual.bytes) {
            throw "the $area area is $($actual.bytes) bytes, the bundle manifest records $($recorded.bytes)."
        }
        if ([int]$recorded.files -ne [int]$actual.files) {
            throw "the $area area holds $($actual.files) files, the bundle manifest records $($recorded.files)."
        }
    }
}

# The app binaries, the runtime patch proof and the SDK record, re-read from disk.
function Assert-BundleApp {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $app = $Manifest.app
    if ($null -eq $app) { throw 'the bundle manifest records no application files.' }
    foreach ($record in @($app.exe, $app.dll, $app.runtimeconfig)) {
        Assert-BundleFileRecord -Release $Release -Record $record -Label 'application file' | Out-Null
    }
    $configPath = Get-BundleFullPath -Release $Release -Relative ([string]$app.runtimeconfig.path)
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks)
    if ($frameworks.Count -lt 1) { throw "StoneText.runtimeconfig.json at $($app.runtimeconfig.path) declares no includedFrameworks." }
    $version = [string]$frameworks[0].version
    if ($version -ne [string]$app.pinned_framework_version) {
        throw "the shipped runtimeconfig targets framework version $version, the bundle manifest pins $($app.pinned_framework_version) (and records $($app.framework_version))."
    }
    if ([string]$app.framework_version -ne $version) {
        throw "the bundle manifest records framework version $($app.framework_version), the shipped runtimeconfig says $version."
    }

    $runtimePin = $Manifest.runtime_pin
    if ($null -eq $runtimePin) { throw 'the bundle manifest records no runtime pin.' }
    $pinned = [string]$runtimePin.pinned_version
    if (-not $pinned) { throw 'the bundle manifest records an empty pinned runtime version.' }
    $hostFiles = @($runtimePin.files)
    if ($hostFiles.Count -lt 1) { throw 'the bundle manifest records no .NET host files.' }
    foreach ($hostFile in $hostFiles) {
        $full = Assert-BundleFileRecord -Release $Release -Record $hostFile -Label '.NET host file'
        if ($hostFile.version_checked) {
            $observed = Get-BundleFileVersion -Path $full
            if ($observed -ne [string]$hostFile.product_version) {
                throw ".NET host file $($hostFile.path) reports version '$observed', the bundle manifest records '$($hostFile.product_version)'."
            }
        }
    }

    $sdk = $Manifest.sdk
    if ($null -eq $sdk) { throw 'the bundle manifest records no SDK identity.' }
    $sdkMinimum = [string]$sdk.minimum
    $sdkObserved = [string]$sdk.observed
    if (-not $sdkMinimum -or -not $sdkObserved) {
        throw "the bundle manifest records an incomplete SDK identity: minimum '$sdkMinimum', observed '$sdkObserved'."
    }
    Assert-BuildSdkVersion -Version $sdkObserved -Minimum $sdkMinimum -Context 'the bundle manifest'
    if ([string]$sdk.runtime_version_pinned -ne $pinned) {
        throw "the bundle manifest records runtime_version_pinned $($sdk.runtime_version_pinned) but a runtime pin of $pinned."
    }
}
