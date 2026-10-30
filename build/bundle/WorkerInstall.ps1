<#
.SYNOPSIS
    Returns the pinned worker artifacts keyed by pin name, in declared order.

.DESCRIPTION
    The one pin table. It answers by pin name, downloads nothing and writes nothing to the host,
    so a caller that only needs the hashes (the manifest stage) never touches the network.

.OUTPUT
    An ordered table of pin records keyed by name, in declared order.
#>
function Get-WorkerPins {
    $table = [ordered]@{}
    foreach ($pin in @(
            # --- Pinned artifacts: name, URL, SHA-256. A mismatch is a hard failure. ---
            @{ name = 'python-3.12.10-embed-amd64.zip'; url = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip'; sha256 = '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3' }
            @{ name = 'get-pip.py'; url = 'https://bootstrap.pypa.io/pip/get-pip.py'; sha256 = 'f4448a01e3ab2914c65f4ca59d4cacba6b2dbde19a483fbac46587f8bbaff424' }
            @{ name = 'pip-26.2.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/3f/06/3e4420302363fbb71be3c7f35ce042f54bfca330e3e66b3a2e3c4cca579f/pip-26.2.2-py3-none-any.whl'; sha256 = 'fd7f4dfa8190e014013b9f08f3e973f4e4c26ffd179a204895533a7254813a70' }
            @{ name = 'en_core_web_sm-3.8.0-py3-none-any.whl'; url = 'https://github.com/explosion/spacy-models/releases/download/en_core_web_sm-3.8.0/en_core_web_sm-3.8.0-py3-none-any.whl'; sha256 = '1932429db727d4bff3deed6b34cfc05df17794f4a52eeb26cf8928f7c1a0fb85' }
            @{ name = 'entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'; sha256 = 'c67654ac10b3b49371544ccaf8ed76d224f0d274d23f7f7ea09e74f173ddbe06' }
            @{ name = 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'; sha256 = '9b301a05eff4573d34ad2672f310110b716801759470044b07d1979a0dbb50d8' }
            @{ name = 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'; sha256 = '5f3cdf9880f4f70b3aa0a88a5f4fea78aafaeff52b8f1a4a8712a47939bb1d0d' }
            @{ name = 'hf_L6_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/config.json'; sha256 = '701910395dc211b902e685089657ccb437ad4f8a7a6b3cae708f7030fc12ba73' }
            @{ name = 'hf_L6_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/vocab.txt'; sha256 = '07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3' }
            @{ name = 'hf_L6_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/pytorch_model.bin'; sha256 = '58058a678878a286bab61eb65b4df352a7a542358143f3518bb82d84e495d2d3' }
            @{ name = 'hf_L12_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/config.json'; sha256 = '887ee20f3594eacdd08318d1c096014389dca4672e3041892916abd17a80c90c' }
            @{ name = 'hf_L12_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/vocab.txt'; sha256 = '07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3' }
            @{ name = 'hf_L12_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/pytorch_model.bin'; sha256 = '874977abfe5eb5c3c1ce5156314da7ee75b00661556b94fc7167201860dd489a' }
            # --- Edge worker bundle: pinned edge-tts and its full dependency closure (wheels only). ---
            @{ name = 'edge_tts-7.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/35/86/3b97d755992777d5a9ca0e45a8ec96cc9858b2d6dd8f65f3f688d60e8709/edge_tts-7.3.1-py3-none-any.whl'; ; sha256 = '2a3c79d6235a7a736d681233823ce5492e829b43eb47beae49aa181237a8f9a4' }
            @{ name = 'aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ae/ce/1f08114679d49655b30a6e0a29858375c94b82c1de1a0bd0a20c2fee8b02/aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; ; sha256 = '2cc38a4f2b516bef1714e690df87a0e043faf1a7693c82d860091684453d5111' }
            @{ name = 'aiohappyeyeballs-2.7.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/43/1947f06babed6b3f1d7f38b0c767f52df66bfb2bc10b468c4a7de9eceff2/aiohappyeyeballs-2.7.1-py3-none-any.whl'; ; sha256 = '9243213661e29250eb41368e5daa826fc017156c3b8a11440826b2e3ed376472' }
            @{ name = 'aiosignal-1.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fb/76/641ae371508676492379f16e2fa48f4e2c11741bd63c48be4b12a6b09cba/aiosignal-1.4.0-py3-none-any.whl'; ; sha256 = '053243f8b92b990551949e63930a839ff0cf0b0ebbe0597b0f3fb19e1a0fe82e' }
            @{ name = 'attrs-26.1.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/64/b4/17d4b0b2a2dc85a6df63d1157e028ed19f90d4cd97c36717afef2bc2f395/attrs-26.1.0-py3-none-any.whl'; ; sha256 = 'c647aa4a12dfbad9333ca4e71fe62ddc36f4e63b2d260a37a8b83d2f043ac309' }
            @{ name = 'certifi-2026.10.19-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c4/51/29046e48f693c54e5b7412216d447a1d8362c9653148d98c02cdf65fa733/certifi-2026.10.19-py3-none-any.whl'; ; sha256 = '42d35340cc5b9ba78e818ddbff0c5b1c2b779de448a340fd1b989f5fa8670e1b' }
            @{ name = 'frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b8/af/38e51a553dd66eb064cdf193841f16f077585d4d28394c2fa6235cb41765/frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; ; sha256 = '34187385b08f866104f0c0617404c8eb08165ab1272e884abc89c112e9c00746' }
            @{ name = 'idna-3.20-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/a2/bb081bab032533a855d44de1d56f8e8426114ff1ba5d1f07a438a0a654f8/idna-3.20-py3-none-any.whl'; ; sha256 = 'ab7ae7122974553370f0bdb919e1a960b2cd1bc1ef0276416d896db81c14582c' }
            @{ name = 'multidict-7.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/61/0a/11240e5e7d2e986e288f4a6090f569ad00225b7c2c513d4096b36643f9ab/multidict-7.1.0-cp312-cp312-win_amd64.whl'; ; sha256 = '10202ba98cfb3f7eb60da7ca87a2c458a69b7d0d6e4d4388cd6773ebbce89085' }
            @{ name = 'propcache-0.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/7b/6e8ef26f6d510a7916064fec68d55fcbfbdf7eb01e377480d66a122152d8/propcache-0.5.4-cp312-cp312-win_amd64.whl'; ; sha256 = '98914de2c4d7f0f9f4a8c6ea4bf05841f4175796941e3ef7d47eb718f22311fb' }
            @{ name = 'tabulate-0.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/55/db07de81b5c630da5cbf5c7df646580ca26dfaefa593667fc6f2fe016d2e/tabulate-0.10.0-py3-none-any.whl'; ; sha256 = 'f0b0622e567335c8fabaaa659f1b33bcb6ddfe2e496071b743aa113f8774f2d3' }
            @{ name = 'typing_extensions-4.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/49/d3/b8441a820a491ddfc024b0b0cf0393375b75ea13866d9c66727e54c2fc80/typing_extensions-4.16.0-py3-none-any.whl'; ; sha256 = '481caa481374e813c1b176ada14e97f1f67a4539ce9cfeb3f350d78d6370c2e8' }
            @{ name = 'yarl-1.25.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/bb/cc/51a7b4abf4ac593b8e7eb3794b28e5a35ae26eed8bc04787628d215af82f/yarl-1.25.1-cp312-cp312-win_amd64.whl'; ; sha256 = '7d575b54cb3863ef9bc290ea4b009999d55dc237326131e4853cf33e888fee03' }
        )) {
        $table[$pin.name] = $pin
    }
    return $table
}

<#
.SYNOPSIS
    Downloads every pin the worker bundle needs into .work/cache/downloads and returns the table keyed by pin name.

.DESCRIPTION
    Split from Install-WorkerBundle so a caller that only needs the pinned artifacts (the
    deterministic process tests read the interpreter zip straight out of the cache) downloads
    them without assembling the 3 GB bundle. Every file lands through build/core/Download.ps1,
    the one downloader, so the cache heals a truncated entry instead of failing the next run.

.PARAMETER Paths
    The initialized harness record from Initialize-BuildHarness.

.OUTPUT
    The pin table keyed by pin name, in declared order.
#>
function Get-WorkerPinnedDownloads {
    param([Parameter(Mandatory)] $Paths)

    $downloads = $Paths.CacheDownloads
    $pins = Get-WorkerPins
    foreach ($pin in $pins.Values) {
        Get-PinnedDownload -Uri $pin.url -Path (Join-Path $downloads $pin.name) `
            -Label $pin.name -Sha256 $pin.sha256 | Out-Null
    }
    return $pins
}

<#
.SYNOPSIS
    Reports whether the worker bundle is already staged and its committed manifest still names it.

.DESCRIPTION
    Assembly copies 3 GB and resolves packages; a run that only needs the staged runtimes (the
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
    hash-checked against the pins below; every wheel resolves from PyPI into its vendor cache
    with caches redirected into the two work roots. The released application performs zero
    downloads at runtime.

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

    Pass -CleanVendor to discard the cached vendor trees before resolving, e.g. after a
    resolution pulled unwanted distributions that pip --target would otherwise keep in the
    tree. That forces the next run to re-resolve the package sets from the network, so the run
    prints that cost before deleting.

    The manifest pins every shipped asset at its exact production-relative path with bytes and
    SHA-256 (interpreter, ._pth, package RECORDs, patched files, checkpoints, HF snapshot files,
    the spaCy pipeline tree). "Anywhere hash-match" is never accepted: a pin is satisfied only
    by the pinned content at the pinned path.

    Clear the bundle with build/Clear-Work.ps1, which keeps .work/cache and so
    rebuilds from the cached downloads.

.PARAMETER Repo
    The repository root.

.PARAMETER Paths
    The initialized harness record from Initialize-BuildHarness.

.PARAMETER ForceResolve
    Re-resolves the package sets even when the vendor trees already satisfy their pins.

.PARAMETER CleanVendor
    Drops the cached vendor trees before resolving.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Build.ps1 -WorkerManifest
#>
function Install-WorkerBundle {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] $Paths,
        [switch]$ForceResolve,

        # Drops the cached vendor trees before resolving. pip install --target never uninstalls
        # distributions an earlier resolution left behind, so a re-resolve into a used tree
        # silently keeps unwanted extras; a clean re-resolve must start from an empty tree. The
        # removal is limited to the build-time cache, never repo source, and it forces the next
        # run to resolve the package sets from the network again.
        [switch]$CleanVendor
    )

    $work = $Paths.Work
    $downloads = $Paths.CacheDownloads
    $vendor = $Paths.CacheVendor
    $vendorEdge = $Paths.CacheVendorEdge
    $bundle = $Paths.ScratchWorkerBundle
    $temp = $Paths.Temp
    $buildPython = Join-Path $Paths.CachePython 'build/python.exe'
    if (-not ($ForceResolve -or $CleanVendor) -and
        (Test-WorkerBundleStaged -BundleRoot $bundle -ManifestPath (Join-Path $Repo 'build/worker-manifest.json'))) {
        Write-Host "worker bundle already staged: $bundle"
        return
    }
    if ($CleanVendor) {
        Write-Host (('clean vendored resolve requested: removing {0} and {1}. The next resolve downloads and installs the ' +
                'BookNLP and Edge package sets from the network again and rebuilds both vendor trees from scratch; the ' +
                'cached build interpreter at {2} is kept.') -f $vendor, $vendorEdge, $Paths.CachePython)
        Remove-Item $vendor, $vendorEdge -Recurse -Force
        New-Item -ItemType Directory -Force -Path $vendor, $vendorEdge | Out-Null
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
            Repo            = $repo
            Work            = $work
            Downloads       = $downloads
            Temp            = $temp
            CacheVendor     = $vendor
            CacheVendorEdge = $vendorEdge
            Bundle          = $bundle
            Runtime         = Join-Path $bundle ("runtime/" + $spec.Name)
            Workers         = Join-Path $bundle ("workers/" + $spec.Name)
            ProbeRoot       = Join-Path $paths.ScratchProbe 'isolation-probe'
            BuildPython     = $buildPython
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
    $patchEntries = @(foreach ($spec in $specs) {
            [ordered]@{
                source  = $spec.Patch.Source
                targets = @()
            }
        })
    $manifest = [ordered]@{
        generatedAt  = (Get-Date).ToString('o')
        # The fixed key order is the published manifest layout. Each runtime section and package
        # map is filled from its spec record below; a further spec appends its own keys at the end.
        interpreter  = [ordered]@{}
        packages     = [ordered]@{}
        edgePackages = [ordered]@{}
        edge         = [ordered]@{}
        patches      = $patchEntries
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
        }
    }
    foreach ($spec in $specs) {
        foreach ($key in @($spec.Manifest.SectionName, $spec.Manifest.PackagesKey)) {
            if (-not $manifest.Contains($key)) { $manifest[$key] = [ordered]@{} }
        }
    }
    for ($index = 0; $index -lt $specs.Count; $index++) {
        Add-WorkerRuntimeManifestPins -Spec $specs[$index] -Runtime $runtimeRecords[$index] `
            -Manifest $manifest -PatchEntry $patchEntries[$index] -ManifestPins $manifestPins -Pins $pinsByName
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
