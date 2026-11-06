<#
.SYNOPSIS
    Reports whether the worker bundle is already staged and its committed manifest still names it.

.DESCRIPTION
    Assembly stages 3 GB and resolves packages; a run that only needs the staged runtimes (the
    deterministic process tests, a repeat Publish) must not pay that again. The test is the same
    one the publish stage trusts: the committed manifest exists and every runtime it names has
    its interpreter on disk. A changed spec therefore needs -ForceResolve, exactly as before.

.PARAMETER BundleRoot
    .work/scratch/worker-bundle.

.PARAMETER ManifestPath
    build/worker-manifest.json.
#>
function Test-WorkerBundleStaged {
    param(
        [Parameter(Mandatory)] [string]$BundleRoot,
        [Parameter(Mandatory)] [string]$ManifestPath
    )

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { return $false }
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($spec in @(Get-WorkerRuntimeSpecs)) {
        $section = $manifest.($spec.Manifest.SectionName)
        if (-not $section -or -not $section.pythonExePath) { return $false }
        $exe = Join-Path $BundleRoot ($section.pythonExePath -replace '/', '\')
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { return $false }
        # A bundle staged before the launcher strip carries RECORD hashes that name this machine,
        # so it cannot be trusted against the committed manifest: it is re-staged, not reused.
        $packages = Join-Path $BundleRoot ("runtime/$($spec.Name)/packages")
        if (-not (Test-VendoredConsoleScriptsAbsent -PackagesRoot $packages)) {
            Write-Host "worker bundle is stale: $packages still holds pip console-script launchers"
            return $false
        }
    }
    return $true
}

<#
.SYNOPSIS
    Assembles the pinned worker bundles under .work/scratch/worker-bundle and emits build/worker-manifest.json.

.DESCRIPTION
    Loaded by build/Invoke-Build.ps1 and, for Get-WorkerPins, by build/Invoke-Checks.ps1.
    It never emits anything at load.

    Build-time acquisition only: every download lands in .work/cache/downloads and is
    hash-checked against the pins below; every wheel resolves from PyPI into a fresh scratch
    tree, which then replaces the runtime's cache vendor tree in one move, with caches
    redirected into the two work roots. The released application performs zero downloads at
    runtime.

    build/BuildHarness.ps1 sets the tool environment before any child runs and loads the one
    bounded process runner: every child runs through build/core/ProcessRunner.ps1 with a finite
    wall-clock deadline and kill-on-close job ownership, so deadline expiry terminates the
    whole process tree and is a named failure.

    Worker runtimes are assembled by build/bundle/WorkerRuntimeRail.ps1 from the spec records in
    build/bundle/WorkerRuntimes.ps1. This file owns the product-wide assets (models, HF snapshots,
    spaCy pipeline) and the manifest, and never repeats per-runtime assembly.

    Output layout mirrors the portable <APP> folder:
      .work/scratch/worker-bundle/runtime/<name>/     embeddable CPython + vendored packages (+ ._pth)
      .work/scratch/worker-bundle/workers/<name>/     worker source
      .work/scratch/worker-bundle/models/booknlp/big/ three big checkpoints
      .work/scratch/worker-bundle/models/huggingface/ pinned offline HF snapshots
      .work/scratch/worker-bundle/models/spacy/       en_core_web_sm pipeline extracted from its wheel

    The runtime packages directory links every file from the runtime's cache vendor tree, so a
    staged bundle shares those bytes and holds no copy. A resolve builds that tree from an empty
    scratch tree and invalidates the staged runtime before the swap, so a stale bundle runtime
    is never reused after the vendor tree changes.

    The manifest pins every shipped asset at its exact production-relative path with bytes and
    SHA-256 (interpreter, ._pth, package RECORDs, patched files, checkpoints, HF snapshot files,
    the spaCy pipeline tree). "Anywhere hash-match" is never accepted: a pin is satisfied only
    by the pinned content at the pinned path.

    Clear the bundle with build/Invoke-Check.ps1 -Clear, which keeps .work/cache and so
    rebuilds from the cached downloads.

.PARAMETER Repo
    The repository root.

.PARAMETER Paths
    The initialized harness record from Initialize-BuildHarness.

.PARAMETER ForceResolve
    Re-resolves the package sets even when the vendor trees already satisfy their pins.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Build.ps1 -WorkerManifest
#>
function Install-WorkerBundle {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] $Paths,
        [switch]$ForceResolve
    )

    $work = $Paths.Work
    $downloads = $Paths.CacheDownloads
    $vendor = $Paths.CacheVendor
    $bundle = $Paths.ScratchWorkerBundle
    $temp = $Paths.Temp
    $buildPython = Join-Path $Paths.CachePython 'build/python.exe'
    if (-not $ForceResolve -and
        (Test-WorkerBundleStaged -BundleRoot $bundle -ManifestPath (Join-Path $Repo 'build/worker-manifest.json'))) {
        Write-Host "worker bundle already staged: $bundle"
        return
    }

    # --- Pinned artifacts: one table, one downloader. ---
    $pinsByName = Get-WorkerPinnedDownloads -Paths $Paths

    # --- Build-time interpreter: embeddable + pip, kept inside the cache root, never shipped. ---
    $buildPythonDir = Join-Path $Paths.CachePython 'build'
    if (-not (Test-Path $buildPython)) {
        New-Item -ItemType Directory -Force -Path $buildPythonDir | Out-Null
        Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $buildPythonDir
        # The build interpreter needs pip; the shipped runtimes keep the locked-down ._pth.
        Set-Content -Path (Join-Path $buildPythonDir 'python312._pth') -Value "python312.zip`n.`nLib\site-packages`nimport site" -Encoding ASCII
        # get-pip bootstraps pip, and --no-index --find-links makes it install the pinned wheel
        # instead of whatever PyPI serves today: pip writes every package RECORD, so an unpinned
        # pip makes the committed manifest disagree with a rebuild on the next machine.
        $bootstrap = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @(
            (Join-Path $downloads 'get-pip.py'),
            '--no-index', '--find-links', $downloads, 'pip==26.2.2') `
            -WorkingDirectory $buildPythonDir -DeadlineSeconds 1800 `
            -StdoutFile (Join-Path $temp 'get-pip.out') -StderrFile (Join-Path $temp 'get-pip.err')
        if ($bootstrap.ExitCode -ne 0) { throw "pip bootstrap failed (exit $($bootstrap.ExitCode)): $($bootstrap.StdErr)" }
        Get-Content (Join-Path $temp 'get-pip.out') -Tail 1 | Write-Host
    }

    # --- Worker runtimes: one generic rail, one spec record per runtime. ---
    $specs = @(Get-WorkerRuntimeSpecs)
    $runtimeRecords = [System.Collections.Generic.List[object]]::new()
    foreach ($spec in $specs) {
        $context = @{
            Repo          = $repo
            Work          = $work
            Downloads     = $downloads
            Temp          = $temp
            CacheVendor   = $vendor
            ScratchVendor = Join-Path $temp 'vendor'
            Bundle        = $bundle
            Runtime       = Join-Path $bundle ("runtime/" + $spec.Name)
            Workers       = Join-Path $bundle ("workers/" + $spec.Name)
            ProbeRoot     = Join-Path $paths.ScratchProbe 'isolation-probe'
            BuildPython   = $buildPython
        }
        [void]$runtimeRecords.Add((Invoke-WorkerRuntimeAssembly -Spec $spec -Context $context -Pins $pinsByName -ForceResolve:$ForceResolve))
    }

    # --- Models: three big checkpoints, offline HF snapshots, spaCy pipeline. ---
    $models = Join-Path $bundle 'models'
    Remove-Item $models -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'booknlp/big') | Out-Null
    foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
        New-BuildHardLink -Source (Join-Path $downloads $name) -Destination (Join-Path $models "booknlp/big/$name")
    }

    # HF cache layout: refs/main names the pinned commit; the snapshot carries the pinned files.
    $hfSnapshotSpecs = @(
        @{ repo = 'google/bert_uncased_L-6_H-768_A-12'; commit = 'c132ecc85d3d73b460b741cc50aa9ed18446c335'; files = @{ 'config.json' = 'hf_L6_config.json'; 'vocab.txt' = 'hf_L6_vocab.txt'; 'pytorch_model.bin' = 'hf_L6_pytorch_model.bin' } }
        @{ repo = 'google/bert_uncased_L-12_H-768_A-12'; commit = 'cc478efa3482fefe275eb2733363db9713d499ef'; files = @{ 'config.json' = 'hf_L12_config.json'; 'vocab.txt' = 'hf_L12_vocab.txt'; 'pytorch_model.bin' = 'hf_L12_pytorch_model.bin' } }
        @{ repo = 'k2-fsa/OmniVoice'; commit = 'c5fdb5ccb189668d56333f77ba2629f4cd7535f4'; files = @{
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
        @{ repo = 'Systran/faster-distil-whisper-small.en'; commit = 'ef77d90526ccd62cde3808ee70626a01e5cf83e4'; files = @{
                'config.json'              = 'stt_distil_config.json'
                'model.bin'                = 'stt_distil_model.bin'
                'preprocessor_config.json' = 'stt_distil_preprocessor_config.json'
                'tokenizer.json'           = 'stt_distil_tokenizer.json'
                'vocabulary.json'          = 'stt_distil_vocabulary.json'
            }
        }
        @{ repo = 'Systran/faster-whisper-tiny'; commit = 'd90ca5fe260221311c53c58e660288d3deb8d356'; files = @{
                'config.json'    = 'stt_tiny_config.json'
                'model.bin'      = 'stt_tiny_model.bin'
                'tokenizer.json' = 'stt_tiny_tokenizer.json'
                'vocabulary.txt' = 'stt_tiny_vocabulary.txt'
            }
        }
    )
    foreach ($spec in $hfSnapshotSpecs) {
        $repoDir = Join-Path $models ("huggingface/hub/models--" + ($spec.repo -replace '/', '--'))
        New-Item -ItemType Directory -Force -Path (Join-Path $repoDir 'refs') | Out-Null
        Set-Content -Path (Join-Path $repoDir 'refs/main') -Value $spec.commit -NoNewline -Encoding ASCII
        $snapshot = Join-Path $repoDir ("snapshots/" + $spec.commit)
        New-Item -ItemType Directory -Force -Path $snapshot | Out-Null
        foreach ($fileName in @($spec.files.Keys | Sort-Object)) {
            New-BuildHardLink -Source (Join-Path $downloads $spec.files[$fileName]) -Destination (Join-Path $snapshot $fileName)
        }
    }

    # Fresh extraction state: a stale spacy-model staging tree from an earlier run mixes old files
    # into the wheel layout and breaks the flatten step.
    $spacyStaging = Join-Path $temp 'spacy-model'
    Remove-Item $spacyStaging -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Force (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') $spacyStaging
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'spacy') | Out-Null
    Remove-Item (Join-Path $models 'spacy/en_core_web_sm') -Recurse -Force -ErrorAction SilentlyContinue
    Move-Item (Join-Path $spacyStaging 'en_core_web_sm') (Join-Path $models 'spacy/en_core_web_sm')
    # The wheel's package dir nests a duplicate loadable pipeline in a versioned subfolder; the app
    # and worker load the model by explicit path (spacy.load), which requires config.cfg at the root.
    $stagedModel = Join-Path $models 'spacy/en_core_web_sm'
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) {
        $versioned = @(Get-ChildItem $stagedModel -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'config.cfg') })
        if ($versioned.Count -ne 1) { throw 'spaCy wheel layout unexpected: no single versioned model folder with config.cfg.' }
        foreach ($nested in @(Get-ChildItem (Join-Path $versioned[0].FullName '*') -Force)) {
            Move-Item $nested.FullName $stagedModel -Force
        }
        Remove-Item $versioned[0].FullName -Recurse -Force
    }
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) { throw 'staged spaCy model lacks config.cfg.' }

    # --- Manifest: exact interpreter/package/model pins and hashes (worker portion of the build). ---
    # Every shipped asset is pinned at its exact production-relative path (bytes + SHA-256) in the
    # top-level "pins" array; the published app and the C# runtime verify exactly those paths.
    $manifestPins = [System.Collections.Generic.List[object]]::new()
    # Keyed by runtime name: a runtime that owns no patch (the CUDA provider ships upstream
    # bytes unchanged) contributes no entry, so worker-manifest.json never carries an empty patch.
    $patchEntries = [ordered]@{}
    foreach ($spec in $specs) {
        if (-not ($spec.ContainsKey('Patch') -and $spec.Patch)) { continue }
        $patchEntries[$spec.Name] = [ordered]@{
            source  = $spec.Patch.Source
            targets = @()
        }
    }
    $manifest = [ordered]@{
        # No timestamp: every field here must be a function of the pins alone, or the committed
        # file would differ on each machine and every rebuild would leave the tree dirty. Git
        # answers "when" for the record.
        # The fixed key order is the published manifest layout. Each runtime section and package
        # map is filled from its spec record below; a further spec appends its own keys at the end.
        interpreter  = [ordered]@{}
        packages     = [ordered]@{}
        edgePackages = [ordered]@{}
        edge         = [ordered]@{}
        patches      = @($patchEntries.Values)
        models       = [ordered]@{}
        spacyModel   = [ordered]@{
            name      = 'en_core_web_sm-3.8.0'
            wheel     = 'en_core_web_sm-3.8.0-py3-none-any.whl'
            sha256    = $pinsByName['en_core_web_sm-3.8.0-py3-none-any.whl'].sha256
            loadedVia = 'explicit model location models/spacy/en_core_web_sm'
            path      = 'models/spacy/en_core_web_sm'
        }
        layout       = [ordered]@{
            runtime     = 'runtime/booknlp (embeddable CPython, packages, native DLLs)'
            workers     = 'workers/booknlp (worker.py, protocol.py, analysis.py, booknlp_result.py)'
            checkpoints = 'models/booknlp/big'
            huggingface = 'models/huggingface (offline refs/snapshots cache)'
            spacy       = 'models/spacy/en_core_web_sm'
            edge        = 'runtime/edge (embeddable CPython, vendored edge-tts) + workers/edge'
            omnivoice   = 'runtime/omnivoice (embeddable CPython, vendored CUDA torch) + workers/omnivoice'
            stt         = 'runtime/stt (embeddable CPython, vendored faster-whisper, CUDA-first) + workers/stt'
        }
    }
    foreach ($spec in $specs) {
        foreach ($key in @($spec.Manifest.SectionName, $spec.Manifest.PackagesKey)) {
            if (-not $manifest.Contains($key)) { $manifest[$key] = [ordered]@{} }
        }
    }
    for ($index = 0; $index -lt $specs.Count; $index++) {
        Add-WorkerRuntimeManifestPins -Spec $specs[$index] -Runtime $runtimeRecords[$index] `
            -Manifest $manifest -PatchEntry $patchEntries[$specs[$index].Name] -ManifestPins $manifestPins -Pins $pinsByName
    }

    # Model pins: exact production paths, including the HF snapshot layout.
    foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
        $manifest.models[$name] = [ordered]@{
            path   = "models/booknlp/big/$name"
            sha256 = $pinsByName[$name].sha256
            bytes  = (Get-Item (Join-Path $downloads $name)).Length
        }
        Add-WorkerManifestPin -ManifestPins $manifestPins -Path "models/booknlp/big/$name" -File (Join-Path $models "booknlp/big/$name") -What "BookNLP checkpoint $name"
    }
    foreach ($spec in $hfSnapshotSpecs) {
        $repoDirName = "models--" + ($spec.repo -replace '/', '--')
        foreach ($fileName in @($spec.files.Keys | Sort-Object)) {
            $downloadName = $spec.files[$fileName]
            $productionPath = "models/huggingface/hub/$repoDirName/snapshots/$($spec.commit)/$fileName"
            $productionFile = Join-Path (Join-Path (Join-Path (Join-Path $models 'huggingface/hub') $repoDirName) "snapshots/$($spec.commit)") $fileName
            $manifest.models[$downloadName] = [ordered]@{
                path   = $productionPath
                sha256 = $pinsByName[$downloadName].sha256
                bytes  = (Get-Item (Join-Path $downloads $downloadName)).Length
            }
            Add-WorkerManifestPin -ManifestPins $manifestPins -Path $productionPath -File $productionFile -What "HF snapshot $downloadName"
        }
    }

    # spaCy pipeline pins: every shipped file of the staged model at its exact production path.
    foreach ($modelFile in @(Get-ChildItem $stagedModel -Recurse -File | Sort-Object FullName)) {
        $relative = $modelFile.FullName.Substring($stagedModel.Length).TrimStart('\').Replace('\', '/')
        Add-WorkerManifestPin -ManifestPins $manifestPins -Path "models/spacy/en_core_web_sm/$relative" -File $modelFile.FullName -What "spaCy pipeline file $relative"
    }

    $manifest.pins = $manifestPins
    # The manifest is a committed record, so it is written with LF like every other tracked file:
    # Set-Content would emit CRLF on this platform and leave the working copy at odds with the index.
    $manifestText = ($manifest | ConvertTo-Json -Depth 6) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText((Join-Path $repo 'build/worker-manifest.json'), $manifestText + "`n", [System.Text.UTF8Encoding]::new($false))

    Write-Host "Worker bundle ready: $bundle ($($manifestPins.Count) pinned production assets)"
    Write-Host 'Manifest: build/worker-manifest.json'
}
