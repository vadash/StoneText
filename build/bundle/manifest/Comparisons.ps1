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
# and the RECORD must still describe the tree it ships with. Recorded sets are compared both
# ways, so a package that vanished or appeared is named.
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
            $distInfo = [string]$package.path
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
            Test-BundleRecordTree -Release $Release -PackagesRoot $packagesRoot -DistInfo (Get-BundlePathLeaf $distInfo) `
                -PatchedTargets @($Manifest.patches | ForEach-Object { $_.targets } | ForEach-Object { [string]$_.path })
        }

        # One predicate for both directions: every dist-info on disk is recorded, accounted for
        # by a recorded distribution or by a recorded patch target's own package.
        $recordedDirs = @($packages | ForEach-Object { Get-BundlePathLeaf ([string]$_.path) })
        $onDiskDirs = @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Force -Filter '*.dist-info' |
                ForEach-Object { $_.Name } | Sort-Object)
        Assert-BundleSet -Label "$runtime vendored distributions" -Recorded @($recordedDirs | Sort-Object -Unique) -OnDisk $onDiskDirs
    }
}

# Every RECORD entry of one distribution must still hold on disk, except the owned patch
# targets, which are pinned individually with their after-patch hashes.
function Test-BundleRecordTree {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PackagesRoot,
        [Parameter(Mandatory)] [string]$DistInfo,
        [string[]]$PatchedTargets = @()
    )

    $recordPath = Join-Path (Join-Path $PackagesRoot $DistInfo) 'RECORD'
    if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) {
        throw "vendored distribution $DistInfo ships no RECORD at $recordPath"
    }
    $distInfoName = Get-BundlePathLeaf $DistInfo
    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
        if (-not $line.Trim()) { continue }
        $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
        $relative = $fields[0].relativePath
        $hashField = $fields[0].hash
        $sizeField = $fields[0].size
        if (-not $hashField) { continue }
        $candidate = Resolve-BundleRecordTarget -PackagesRoot $rootFull -Relative $relative
        $candidateRelative = Get-BundleRelativePath -Release $Release -Full $candidate
        if ($PatchedTargets -contains $candidateRelative) { continue }
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "vendored distribution $distInfoName is missing a recorded file: $relative ($candidate)"
        }
        if ($sizeField -and [long](Get-Item -LiteralPath $candidate).Length -ne [int64]$sizeField) {
            throw "vendored distribution $distInfoName file $relative is $((Get-Item -LiteralPath $candidate).Length) bytes, RECORD records $sizeField."
        }
        if (-not $hashField.StartsWith('sha256=')) {
            throw "vendored distribution $distInfoName file $relative carries an unsupported RECORD hash: $hashField."
        }
        $base64 = $hashField.Substring(7).Replace('-', '+').Replace('_', '/')
        switch ($base64.Length % 4) {
            2 { $base64 += '==' }
            3 { $base64 += '=' }
        }
        $expected = [System.BitConverter]::ToString([System.Convert]::FromBase64String($base64)).Replace('-', '').ToLowerInvariant()
        $actual = Get-BuildSha256 $candidate
        if ($actual -ne $expected) {
            throw "vendored distribution $distInfoName file $relative has sha256 $actual, RECORD records $expected; the shipped package tree is corrupt."
        }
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

# The staged Phonon runtime re-hashed where it ships: the executable, every model file, the
# catalog and each voice tensor it names, plus the directory sets and the path the executable
# is recorded at. A stage that lost a tensor or gained one fails here by name.
function Assert-BundlePhonon {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $phonon = $Manifest.phonon
    if ($null -eq $phonon) { throw 'the bundle manifest records no Phonon stage.' }
    if ([string]::IsNullOrWhiteSpace([string]$phonon.version)) {
        throw 'the bundle manifest records no Phonon version.'
    }
    if ([string]::IsNullOrWhiteSpace([string]$phonon.reported_version)) {
        throw 'the bundle manifest records no Phonon reported_version.'
    }
    $directory = [string]$phonon.directory
    $executable = $phonon.executable
    if ($null -eq $executable) { throw 'the bundle manifest records no Phonon executable.' }
    $expectedExecutable = "$directory/$([string]$executable.name)"
    if ([string]$executable.path -ne $expectedExecutable) {
        throw "the bundle manifest records the Phonon executable at $($executable.path); the stage puts it at $expectedExecutable."
    }
    Assert-BundleFileRecord -Release $Release -Record $executable -Label 'Phonon executable' | Out-Null

    $model = $phonon.model
    if ($null -eq $model) { throw 'the bundle manifest records no Phonon model.' }
    $modelDirectory = [string]$model.directory
    $modelFiles = @($model.files)
    if ($modelFiles.Count -lt 1) { throw 'the bundle manifest records no Phonon model files.' }
    foreach ($file in $modelFiles) {
        Assert-BundleFileRecord -Release $Release -Record $file -Label 'Phonon model file' | Out-Null
    }
    $onDiskModel = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $modelDirectory) -File -Force |
            ForEach-Object { $_.Name })
    $recordedModel = @($modelFiles | ForEach-Object { [System.IO.Path]::GetFileName([string]$_.path) })
    Assert-BundleSet -Label "Phonon model directory $modelDirectory" -Recorded $recordedModel -OnDisk @($onDiskModel | Sort-Object)

    $catalog = $phonon.catalog
    if ($null -eq $catalog) { throw 'the bundle manifest records no Phonon catalog.' }
    Assert-BundleFileRecord -Release $Release -Record $catalog -Label 'Phonon catalog' | Out-Null
    $voices = @($catalog.voices)
    if ($voices.Count -lt 1) { throw 'the bundle manifest records no Phonon voices.' }
    $voiceNames = [System.Collections.Generic.List[string]]::new()
    foreach ($voice in $voices) {
        if ([string]::IsNullOrWhiteSpace([string]$voice.voice_id)) {
            throw "the bundle manifest records a Phonon voice at $($voice.path) with no voice_id."
        }
        Assert-BundleFileRecord -Release $Release -Record $voice -Label "Phonon voice '$($voice.voice_id)'" | Out-Null
        $voiceNames.Add([System.IO.Path]::GetFileName([string]$voice.path))
    }
    $voicesDirectory = [string]$catalog.directory
    if ([string]::IsNullOrWhiteSpace($voicesDirectory)) {
        throw 'the bundle manifest records no Phonon voices directory.'
    }
    $onDiskVoices = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $voicesDirectory) -File -Force |
            ForEach-Object { $_.Name })
    Assert-BundleSet -Label "Phonon voices directory $voicesDirectory" -Recorded @($voiceNames) -OnDisk @($onDiskVoices | Sort-Object)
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
    if ([string]$sdk.pinned -ne [string]$sdk.observed) {
        throw "the bundle was produced with SDK $($sdk.observed), build/publish.json pins $($sdk.pinned)."
    }
    if ([string]$sdk.runtime_version_pinned -ne $pinned) {
        throw "the bundle manifest records runtime_version_pinned $($sdk.runtime_version_pinned) but a runtime pin of $pinned."
    }
}
