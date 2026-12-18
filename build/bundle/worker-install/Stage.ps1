<#
.SYNOPSIS
    Materializes the worker staging inputs: the build interpreter, one runtime, the model tree,
    the worker sources and the path-only worker manifest.

.DESCRIPTION
    Loaded by build/bundle/WorkerInstall.ps1. Nothing here emits at load.

    Build-time acquisition only: every download lands in .work/cache/downloads through
    build/Invoke-Fetch.ps1 and every wheel resolves from that cache into a fresh scratch tree,
    which then replaces the runtime's cache vendor tree in one move. The released application
    performs zero downloads at runtime.

    The cache layout mirrors the portable <APP> folder:
      .work/cache/worker/runtime/<name>/     embeddable CPython + linked packages (+ ._pth)
      .work/cache/worker/workers/<name>/     worker source
      .work/cache/worker/models/booknlp/big/ three big checkpoints
      .work/cache/worker/models/huggingface/ pinned offline HF snapshots
      .work/cache/worker/models/spacy/       en_core_web_sm pipeline extracted from its wheel

    The runtime packages directory links every file from the runtime's cache vendor tree, so a
    staged runtime shares those bytes and holds no copy. A resolve builds that tree from an empty
    scratch tree and invalidates the staged runtime before the swap, so a stale runtime is never
    reused after the vendor tree changes.

    The manifest carries paths and section data only: no byte counts, no hashes.

.PARAMETER Repo
    The repository root.

.PARAMETER Paths
    The build layout record from Initialize-BuildEnv.

.PARAMETER SpecId
    The runtime spec name, one of Get-WorkerRuntimeSpecs.

.PARAMETER BundleRoot
    The staged worker root (.work/cache/worker).

.PARAMETER Destination
    The manifest file to write.
#>

<#
.SYNOPSIS
    Extracts the build-time interpreter and bootstraps pip from the pinned wheel.

.DESCRIPTION
    The build interpreter lives inside the cache root and never ships: it resolves packages into
    the vendor trees. The shipped runtimes keep the locked-down ._pth.

.PARAMETER Paths
    The build layout record from Initialize-BuildEnv.
#>
function Install-WorkerBuildPython {
    param([Parameter(Mandatory)] $Paths)

    $downloads = $Paths.CacheDownloads
    $buildPythonDir = Join-Path $Paths.CachePython 'build'
    # Invoke-Fetch gates skipping with its ready marker, so reaching this unit always rebuilds
    # cleanly from the planted archive before swapping the interpreter into place whole.
    $scratch = Join-Path $Paths.Temp 'python-build'
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $scratch | Out-Null
    Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $scratch
    Set-Content -Path (Join-Path $scratch 'python312._pth') -Value "python312.zip`n.`nLib\site-packages`nimport site" -Encoding ASCII
    $buildPython = Join-Path $scratch 'python.exe'
    # get-pip bootstraps pip, and --no-index --find-links makes it install the pinned wheel from
    # the cache instead of whatever PyPI serves today.
    $bootstrap = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @(
        (Join-Path $downloads 'get-pip.py'),
        '--no-index', '--find-links', $downloads, 'pip==26.2.2') `
        -WorkingDirectory $scratch -DeadlineSeconds 1800 `
        -StdoutFile (Join-Path $Paths.Temp 'get-pip.out') -StderrFile (Join-Path $Paths.Temp 'get-pip.err')
    if ($bootstrap.ExitCode -ne 0) { throw "pip bootstrap failed (exit $($bootstrap.ExitCode)): $($bootstrap.StdErr)" }
    Get-Content (Join-Path $Paths.Temp 'get-pip.out') -Tail 1 | Write-Host
    # The one sdist in the closures (docopt) builds with --no-build-isolation, which uses this
    # interpreter, so its setuptools must live here. Same --no-index --find-links pinning as above.
    $seed = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @(
        '-m', 'pip', 'install', '--no-index', '--find-links', $downloads, 'setuptools==84.2.1') `
        -WorkingDirectory $scratch -DeadlineSeconds 1800 `
        -StdoutFile (Join-Path $Paths.Temp 'seed-setuptools.out') -StderrFile (Join-Path $Paths.Temp 'seed-setuptools.err')
    if ($seed.ExitCode -ne 0) { throw "build setuptools seed failed (exit $($seed.ExitCode)): $($seed.StdErr)" }
    Get-Content (Join-Path $Paths.Temp 'seed-setuptools.out') -Tail 1 | Write-Host
    Move-BuildVendorTree -Source $scratch -Destination $buildPythonDir
}

<#
.SYNOPSIS
    Assembles one worker runtime end to end into the cache worker root.

.DESCRIPTION
    One spec record, one pass: pip resolve into a fresh scratch tree, dedupe the dist-infos, the
    owned patch, the console-script strip, the vendor swap into the cache, the embeddable
    scaffold, the package links, the STT CUDA DLL links, the native DLL copies and the worker
    source copy.

.PARAMETER Repo
    The repository root.

.PARAMETER Paths
    The build layout record from Initialize-BuildEnv.

.PARAMETER SpecId
    The runtime spec name, one of Get-WorkerRuntimeSpecs.
#>
function Install-WorkerRuntimeUnit {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] [string]$SpecId
    )

    $spec = @(Get-WorkerRuntimeSpecs) | Where-Object { $_.Name -eq $SpecId } | Select-Object -First 1
    if (-not $spec) { throw "worker runtime spec not found: $SpecId" }

    $context = @{
        Repo          = $Repo
        Work          = $Paths.Work
        Downloads     = $Paths.CacheDownloads
        Temp          = $Paths.Temp
        CacheVendor   = $Paths.CacheVendor
        ScratchVendor = Join-Path $Paths.Temp 'vendor'
        Bundle        = $Paths.CacheWorker
        Runtime       = Join-Path $Paths.CacheWorker ("runtime/" + $spec.Name)
        Workers       = Join-Path $Paths.CacheWorker ("workers/" + $spec.Name)
        SharedCu128   = Join-Path $Paths.CacheWorker 'runtime/shared-cu128/packages'
        BuildPython   = Join-Path $Paths.CachePython 'build/python.exe'
    }
    Invoke-WorkerRuntimeAssembly -Spec $spec -Context $context
}

<#
.SYNOPSIS
    Hard-links the BookNLP checkpoints, builds the HF hub snapshots and extracts the spaCy model.

.DESCRIPTION
    Every model byte comes from the download cache through a hard link, so the cache worker tree
    holds no copy. The Hugging Face layout is the offline cache layout the worker resolves
    against: refs/main names the pinned commit and the snapshot carries that commit's files.

.PARAMETER Paths
    The build layout record from Initialize-BuildEnv.
#>
function Install-WorkerModelsUnit {
    param([Parameter(Mandatory)] $Paths)

    $downloads = $Paths.CacheDownloads
    $models = Join-Path $Paths.CacheWorker 'models'
    Remove-Item -LiteralPath $models -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'booknlp/big') | Out-Null

    foreach ($name in @(Get-WorkerBookNlpModels)) {
        New-BuildHardLink -Source (Join-Path $downloads $name) -Destination (Join-Path $models "booknlp/big/$name")
    }

    # HF cache layout: refs/main names the pinned commit; the snapshot carries the pinned files.
    foreach ($snapshot in @(Get-WorkerModelSnapshots)) {
        $repoDir = Join-Path $models ('huggingface/hub/models--' + ($snapshot.Repo -replace '/', '--'))
        New-Item -ItemType Directory -Force -Path (Join-Path $repoDir 'refs') | Out-Null
        Set-Content -Path (Join-Path $repoDir 'refs/main') -Value $snapshot.Commit -NoNewline -Encoding ASCII
        $snapshotDir = Join-Path $repoDir ('snapshots/' + $snapshot.Commit)
        New-Item -ItemType Directory -Force -Path $snapshotDir | Out-Null
        foreach ($fileName in @($snapshot.Files.Keys | Sort-Object)) {
            New-BuildHardLink -Source (Join-Path $downloads $snapshot.Files[$fileName]) -Destination (Join-Path $snapshotDir $fileName)
        }
    }

    # Fresh extraction state: a stale staging tree from an earlier run mixes old files into the
    # wheel layout and breaks the flatten step.
    $spacyStaging = Join-Path $Paths.Temp 'spacy-model'
    Remove-Item -LiteralPath $spacyStaging -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Force (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') $spacyStaging
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'spacy') | Out-Null
    $stagedModel = Join-Path $models 'spacy/en_core_web_sm'
    Remove-Item -LiteralPath $stagedModel -Recurse -Force -ErrorAction SilentlyContinue
    Move-Item (Join-Path $spacyStaging 'en_core_web_sm') $stagedModel
    # The wheel's package dir nests a duplicate loadable pipeline in a versioned subfolder; the app
    # and worker load the model by explicit path (spacy.load), which requires config.cfg at the root.
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) {
        $versioned = @(Get-ChildItem $stagedModel -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'config.cfg') })
        if ($versioned.Count -ne 1) { throw 'spaCy wheel layout unexpected: no single versioned model folder with config.cfg.' }
        foreach ($nested in @(Get-ChildItem (Join-Path $versioned[0].FullName '*') -Force)) {
            Move-Item $nested.FullName $stagedModel -Force
        }
        Remove-Item $versioned[0].FullName -Recurse -Force
    }
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) { throw 'staged spaCy model lacks config.cfg.' }
}

<#
.SYNOPSIS
    Copies the worker sources and each runtime's protocol copy into a staged folder.

.PARAMETER Repo
    The repository root.

.PARAMETER Destination
    The folder that receives a workers/ tree.
#>
function Copy-WorkerSources {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Destination
    )

    $workers = Join-Path $Destination 'workers'
    Remove-Item -LiteralPath $workers -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $workers | Out-Null
    Copy-Item (Join-Path (Join-Path $Repo 'workers') '*') $workers -Recurse -Force
    # Machine-Python runs leave __pycache__ beside the worker sources; the runtimes
    # exclude those at their own staging, but this copy does not, so strip them here.
    # The BundleRelocation smoke scans the relocated copy absolutely: any shipped
    # bytecode fails the pristine-folder proof even though the app launches with -B -I.
    Get-ChildItem -LiteralPath $workers -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -eq '__pycache__' -or $_.Extension -eq '.pyc' } |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    # The single protocol source is vendored into each shipped worker tree under the name the
    # worker imports, exactly as the runtime assembly does.
    foreach ($spec in @(Get-WorkerRuntimeSpecs | Where-Object {
                -not ($_.ContainsKey('PackagesOnly') -and $_.PackagesOnly)
            })) {
        Copy-Item -LiteralPath (Join-Path $Repo $spec.SharedProtocol) `
            -Destination (Join-Path $Destination ($spec.WorkerSource + '/protocol.py')) -Force
    }
}

<#
.SYNOPSIS
    Writes the app-facing worker manifest at its production path.

.DESCRIPTION
    The manifest names every shipped asset at its production-relative path with a description,
    plus the section data the app reads (including the model revisions of the OmniVoice and STT
    snapshots). It carries no byte counts and no hashes.

.PARAMETER Repo
    The repository root.

.PARAMETER BundleRoot
    The staged worker root the manifest describes.

.PARAMETER Destination
    The manifest file to write.
#>
function Write-WorkerManifest {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$BundleRoot,
        [Parameter(Mandatory)] [string]$Destination
    )

    $specs = @(Get-WorkerRuntimeSpecs | Where-Object {
            -not ($_.ContainsKey('PackagesOnly') -and $_.PackagesOnly)
        })
    $pins = [System.Collections.Generic.List[object]]::new()
    $patches = [System.Collections.Generic.List[object]]::new()

    # The fixed key order is the published manifest layout.
    $manifest = [ordered]@{
        interpreter = [ordered]@{}
        packages    = [ordered]@{}
        edge        = [ordered]@{}
        omnivoice   = [ordered]@{}
        stt         = [ordered]@{}
        spacyModel  = [ordered]@{
            name      = 'en_core_web_sm-3.8.0'
            wheel     = 'en_core_web_sm-3.8.0-py3-none-any.whl'
            loadedVia = 'explicit model location models/spacy/en_core_web_sm'
            path      = 'models/spacy/en_core_web_sm'
        }
        models      = [ordered]@{}
        patches     = @()
        layout      = [ordered]@{
            runtime     = 'runtime/booknlp (embeddable CPython, packages, native DLLs)'
            workers     = 'workers/booknlp (worker.py, protocol.py, analysis.py, booknlp_result.py)'
            checkpoints = 'models/booknlp/big'
            huggingface = 'models/huggingface (offline refs/snapshots cache)'
            spacy       = 'models/spacy/en_core_web_sm'
            edge        = 'runtime/edge (embeddable CPython, vendored edge-tts) + workers/edge'
            omnivoice   = 'runtime/omnivoice (embeddable CPython, shared CUDA torch) + workers/omnivoice'
            stt         = 'runtime/stt (embeddable CPython, vendored faster-whisper, CUDA-first) + workers/stt'
            sharedCu128 = 'runtime/shared-cu128/packages (shared CUDA torch/torchaudio packages linked by omnivoice and stt)'
        }
    }

    foreach ($spec in $specs) {
        $runtimeRoot = "runtime/$($spec.Name)"
        $section = [ordered]@{}
        foreach ($key in $spec.Manifest.StaticFields.Keys) {
            $section[$key] = [string]$spec.Manifest.StaticFields[$key]
        }
        $section['pth'] = @($spec.PthLines)
        $section['pythonExePath'] = "$runtimeRoot/python.exe"
        $section['pthPath'] = "$runtimeRoot/python312._pth"
        $manifest[$spec.Manifest.SectionName] = $section

        Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/python.exe" -What "$($spec.Name) interpreter python.exe"
        Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/python312._pth" -What "$($spec.Name) interpreter ._pth (no import site)"
        foreach ($dll in @($spec.NativeDlls)) {
            Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/$dll" -What "$($spec.Name) native DLL $dll"
        }
        if ($spec.ContainsKey('OptionalNativeDll') -and $spec.OptionalNativeDll) {
            $optional = Join-Path $BundleRoot "$runtimeRoot/$($spec.OptionalNativeDll)"
            if (Test-Path -LiteralPath $optional -PathType Leaf) {
                Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/$($spec.OptionalNativeDll)" -What "$($spec.Name) native DLL $($spec.OptionalNativeDll)"
            }
        }

        # One map entry per dist-info directory name: two versions of one distribution coexist
        # (e.g. setuptools), and a distribution-name key would drop all but the last version.
        $packages = [ordered]@{}
        $packagesRoot = Join-Path $BundleRoot "$runtimeRoot/packages"
        foreach ($distInfo in @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Filter '*.dist-info' -Force | Sort-Object Name)) {
            $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
            $distribution = $parts[0..($parts.Count - 2)] -join '-'
            $version = $parts[-1]
            $packages[$distInfo.Name] = [ordered]@{
                distribution = $distribution
                version      = $version
                path         = "$runtimeRoot/packages/$($distInfo.Name)"
            }
            Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/packages/$($distInfo.Name)/RECORD" -What "$($spec.Name) package RECORD: $distribution $version"
        }
        if ($spec.Manifest.ContainsKey('PackagesKey')) {
            $manifest[$spec.Manifest.PackagesKey] = $packages
        }

        if ($spec.ContainsKey('Patch') -and $spec.Patch) {
            $targets = [System.Collections.Generic.List[object]]::new()
            foreach ($target in @($spec.Patch.Targets)) {
                $relative = $target -replace '\\', '/'
                $targets.Add([ordered]@{ path = "$runtimeRoot/packages/$relative" })
                Add-WorkerManifestPin -Pins $pins -Path "$runtimeRoot/packages/$relative" -What "$($spec.Name) owned patched file $relative"
            }
            $patches.Add([ordered]@{
                    source  = ($spec.Patch.Source -replace '\\', '/')
                    targets = @($targets)
                })
        }
    }
    # The shared CUDA torch/torchaudio tree is linked by both omnivoice and stt, so its package
    # RECORDs are pinned here for startup validation even though it has no section of its own.
    $sharedPackagesRoot = Join-Path $BundleRoot 'runtime/shared-cu128/packages'
    if (-not (Test-Path -LiteralPath $sharedPackagesRoot -PathType Container)) {
        throw "shared CUDA package tree is missing: $sharedPackagesRoot - run build/Invoke-Fetch.ps1"
    }
    foreach ($distInfo in @(Get-ChildItem -LiteralPath $sharedPackagesRoot -Directory -Filter '*.dist-info' -Force | Sort-Object Name)) {
        $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
        $distribution = $parts[0..($parts.Count - 2)] -join '-'
        $version = $parts[-1]
        Add-WorkerManifestPin -Pins $pins -Path "runtime/shared-cu128/packages/$($distInfo.Name)/RECORD" -What "shared CUDA package RECORD: $distribution $version"
    }
    $manifest.patches = @($patches)

    foreach ($name in @(Get-WorkerBookNlpModels)) {
        $manifest.models[$name] = [ordered]@{ path = "models/booknlp/big/$name" }
        Add-WorkerManifestPin -Pins $pins -Path "models/booknlp/big/$name" -What "BookNLP checkpoint $name"
    }
    foreach ($snapshot in @(Get-WorkerModelSnapshots)) {
        $repoDirName = 'models--' + ($snapshot.Repo -replace '/', '--')
        foreach ($fileName in @($snapshot.Files.Keys | Sort-Object)) {
            $downloadName = $snapshot.Files[$fileName]
            $productionPath = "models/huggingface/hub/$repoDirName/snapshots/$($snapshot.Commit)/$fileName"
            $manifest.models[$downloadName] = [ordered]@{ path = $productionPath }
            Add-WorkerManifestPin -Pins $pins -Path $productionPath -What "HF snapshot $downloadName"
        }
    }

    $spacyRoot = Join-Path $BundleRoot 'models/spacy/en_core_web_sm'
    foreach ($file in @(Get-ChildItem -LiteralPath $spacyRoot -Recurse -File -Force | Sort-Object FullName)) {
        $relative = [System.IO.Path]::GetRelativePath($spacyRoot, $file.FullName).Replace('\', '/')
        Add-WorkerManifestPin -Pins $pins -Path "models/spacy/en_core_web_sm/$relative" -What "spaCy pipeline file $relative"
    }

    $workerRoot = Join-Path $Repo 'workers'
    foreach ($file in @(Get-ChildItem -LiteralPath $workerRoot -Recurse -File -Force | Sort-Object FullName)) {
        if ($file.Extension -eq '.pyc' -or $file.FullName -like "*$([IO.Path]::DirectorySeparatorChar)__pycache__$([IO.Path]::DirectorySeparatorChar)*") { continue }
        $relative = [System.IO.Path]::GetRelativePath($workerRoot, $file.FullName).Replace('\', '/')
        Add-WorkerManifestPin -Pins $pins -Path "workers/$relative" -What "worker source $relative"
    }
    foreach ($spec in $specs) {
        $protocolPath = ($spec.WorkerSource -replace '\\', '/') + '/protocol.py'
        Add-WorkerManifestPin -Pins $pins -Path $protocolPath -What "worker protocol copy $protocolPath"
    }

    $manifest.pins = @($pins)
    # The manifest is a committed record, so it is written with LF like every other tracked file:
    # Set-Content would emit CRLF on this platform and leave the working copy at odds with the index.
    $manifestText = ($manifest | ConvertTo-Json -Depth 8) -replace "`r`n", "`n"
    $directory = Split-Path -Parent $Destination
    if ($directory) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
    [System.IO.File]::WriteAllText($Destination, $manifestText + "`n", [System.Text.UTF8Encoding]::new($false))
    Write-Host "Worker manifest: $Destination ($($pins.Count) pinned paths)"
}

<#
.SYNOPSIS
    Appends one path-only pin to the manifest pin list.

.PARAMETER Pins
    The pin list being built.

.PARAMETER Path
    The production-relative path.

.PARAMETER What
    What the path is, for the app's failure text.
#>
function Add-WorkerManifestPin {
    param(
        [Parameter(Mandatory)] $Pins,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$What
    )

    [void]$Pins.Add([ordered]@{
            path = $Path
            what = $What
        })
}

<#
.SYNOPSIS
    The BookNLP checkpoints the worker loads from models/booknlp/big.

.OUTPUT
    The pin names of the three big model files.
#>
function Get-WorkerBookNlpModels {
    return @(
        'entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'
        'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'
        'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'
    )
}

<#
.SYNOPSIS
    The Hugging Face snapshots the offline cache carries, each pinned to one commit.

.OUTPUT
    Records with Repo, Commit and Files (snapshot path to pin name).
#>
function Get-WorkerModelSnapshots {
    return @(
        @{ Repo = 'google/bert_uncased_L-6_H-768_A-12'; Commit = 'c132ecc85d3d73b460b741cc50aa9ed18446c335'; Files = [ordered]@{
                'config.json'       = 'hf_L6_config.json'
                'vocab.txt'         = 'hf_L6_vocab.txt'
                'pytorch_model.bin' = 'hf_L6_pytorch_model.bin'
            }
        }
        @{ Repo = 'google/bert_uncased_L-12_H-768_A-12'; Commit = 'cc478efa3482fefe275eb2733363db9713d499ef'; Files = [ordered]@{
                'config.json'       = 'hf_L12_config.json'
                'vocab.txt'         = 'hf_L12_vocab.txt'
                'pytorch_model.bin' = 'hf_L12_pytorch_model.bin'
            }
        }
        @{ Repo = 'k2-fsa/OmniVoice'; Commit = 'c5fdb5ccb189668d56333f77ba2629f4cd7535f4'; Files = [ordered]@{
                'config.json'                              = 'omni_config.json'
                'model.safetensors'                        = 'omni_model.safetensors'
                'tokenizer.json'                           = 'omni_tokenizer.json'
                'tokenizer_config.json'                    = 'omni_tokenizer_config.json'
                'chat_template.jinja'                      = 'omni_chat_template.jinja'
                'audio_tokenizer/config.json'              = 'omni_audio_tokenizer_config.json'
                'audio_tokenizer/model.safetensors'        = 'omni_audio_tokenizer_model.safetensors'
                'audio_tokenizer/preprocessor_config.json' = 'omni_audio_tokenizer_preprocessor_config.json'
            }
        }
        @{ Repo = 'mobiuslabsgmbh/faster-whisper-large-v3-turbo'; Commit = '0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf'; Files = [ordered]@{
                'config.json'              = 'stt_turbo_config.json'
                'model.bin'                = 'stt_turbo_model.bin'
                'preprocessor_config.json' = 'stt_turbo_preprocessor_config.json'
                'tokenizer.json'           = 'stt_turbo_tokenizer.json'
                'vocabulary.json'          = 'stt_turbo_vocabulary.json'
            }
        }
        # The pipeline config names its segmentation and embedding snapshots by repo id, so both
        # must sit in the cache for the offline load to resolve them. The cache folder keeps the
        # ids the config uses, not the current Hub names.
        @{ Repo = 'pyannote/speaker-diarization-3.1'; Commit = '84fd25912480287da0247647c3d2b4853cb3ee5d'; Files = [ordered]@{
                'config.yaml' = 'stt_diarization_config.yaml'
            }
        }
        @{ Repo = 'pyannote/segmentation-3.0'; Commit = 'e66f3d3b9eb0873085418a7b813d3b369bf160bb'; Files = [ordered]@{
                'config.yaml'       = 'stt_segmentation_config.yaml'
                'pytorch_model.bin' = 'stt_segmentation_model.bin'
            }
        }
        @{ Repo = 'pyannote/wespeaker-voxceleb-resnet34-LM'; Commit = '837717ddb9ff5507820346191109dc79c958d614'; Files = [ordered]@{
                'config.yaml'       = 'stt_embedding_config.yaml'
                'pytorch_model.bin' = 'stt_embedding_model.bin'
            }
        }
    )
}
