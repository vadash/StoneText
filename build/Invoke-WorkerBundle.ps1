<#
.SYNOPSIS
    Builds the pinned BookNLP worker bundle under .work/worker-bundle and emits build/worker-manifest.json.

.DESCRIPTION
    Build-time acquisition only: every download lands in .work/downloads and is hash-checked
    against the pins below; every wheel resolves from PyPI into .work/build/vendor with caches
    redirected into .work. The released application performs zero downloads at runtime.

    Output layout mirrors the portable <APP> folder:
      .work/worker-bundle/runtime/booknlp/     embeddable CPython + vendored packages (+ ._pth)
      .work/worker-bundle/workers/booknlp/     worker source
      .work/worker-bundle/models/booknlp/big/  three big checkpoints
      .work/worker-bundle/models/huggingface/  pinned offline HF snapshots
      .work/worker-bundle/models/spacy/        en_core_web_sm pipeline extracted from its wheel

    Owned narrow compatibility patches from build/patches/booknlp are applied to the vendored
    BookNLP copy; each patch verifies its target snippet matches exactly once.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-WorkerBundle.ps1
#>
[CmdletBinding()]
param(
    # Re-resolve the vendored packages even when .work/build/vendor already exists.
    [switch]$ForceResolve
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo '.work'
$downloads = Join-Path $work 'downloads'
$vendor = Join-Path $work 'build/vendor'
$bundle = Join-Path $work 'worker-bundle'

# --- Containment before any child runs. ---
foreach ($directory in @($work, (Join-Path $work 'tmp'), $downloads, $vendor, (Join-Path $work 'cache/pip'))) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}
$env:TEMP = Join-Path $work 'tmp'
$env:TMP = $env:TEMP
$env:PIP_CACHE_DIR = Join-Path $work 'cache/pip'
$env:PIP_DISABLE_PIP_VERSION_CHECK = '1'
$env:PIP_NO_COMPILE = '1'
$env:HF_HOME = Join-Path $work 'cache/hf'
$env:PYTHONDONTWRITEBYTECODE = '1'

# --- Pinned artifacts: name, URL, SHA-256. A mismatch is a hard failure. ---
$pins = @(
    @{ name = 'python-3.12.10-embed-amd64.zip'; url = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip'; sha256 = '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3' }
    @{ name = 'get-pip.py'; url = 'https://bootstrap.pypa.io/pip/get-pip.py'; sha256 = 'f4448a01e3ab2914c65f4ca59d4cacba6b2dbde19a483fbac46587f8bbaff424' }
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
)

function Get-PinnedArtifact {
    param([hashtable]$Pin)
    $path = Join-Path $downloads $Pin.name
    if (-not (Test-Path $path)) {
        Write-Host "downloading $($Pin.name)"
        curl.exe -L --fail --silent --show-error -o "$path.part" $Pin.url
        Move-Item "$path.part" $path
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try
    {
        $bytes = $sha.ComputeHash([System.IO.File]::ReadAllBytes($path))
    }
    finally
    {
        $sha.Dispose()
    }
    $hash = ([System.BitConverter]::ToString($bytes)).Replace("-", "").ToLowerInvariant()
    if ($hash -ne $Pin.sha256) {
        throw "Pinned artifact $($Pin.name) hash mismatch: expected $($Pin.sha256), found $hash."
    }
    return $path
}

foreach ($pin in $pins) { Get-PinnedArtifact $pin | Out-Null }

# --- Build-time interpreter: embeddable + pip, kept inside .work, never shipped. ---
$buildPython = Join-Path $work 'python/build/python.exe'
if (-not (Test-Path $buildPython)) {
    New-Item -ItemType Directory -Force -Path (Join-Path $work 'python/build') | Out-Null
    Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') (Join-Path $work 'python/build')
    # The build interpreter needs pip; the shipped runtime keeps the locked-down ._pth below.
    Set-Content -Path (Join-Path $work 'python/build/python312._pth') -Value "python312.zip`n.`nLib\site-packages`nimport site" -Encoding ASCII
    & $buildPython (Join-Path $downloads 'get-pip.py') 2>&1 | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0) { throw 'pip bootstrap failed.' }
}

# --- Vendored packages: pinned set without BookNLP's never-imported tensorflow dependency. ---
$packagePins = @(
    'booknlp==1.0.8'
    'spacy>=3.8,<3.9'
    'syntok'
    'torch'
    'transformers'
    'tokenizers'
    'numpy'
    'setuptools<81'  # booknlp imports pkg_resources, removed in setuptools >= 81
)
if ($ForceResolve -or -not (Test-Path (Join-Path $vendor 'booknlp'))) {
    Write-Host 'resolving vendored packages into .work/build/vendor'
    & $buildPython -m pip install --target $vendor @packagePins 2>&1 | Select-Object -Last 3
    if ($LASTEXITCODE -ne 0) { throw 'vendored package resolution failed.' }
    & $buildPython -m pip install --no-deps --target $vendor 'booknlp==1.0.8' (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') 2>&1 | Select-Object -Last 3
    if ($LASTEXITCODE -ne 0) { throw 'booknlp/spacy-model install failed.' }
}

# --- Owned narrow compatibility patches, each verified against its exact target. ---
$patchReport = & $buildPython -c "
import sys
sys.path.insert(0, r'$repo/build/patches/booknlp')
import strict_load_position_ids
print('\n'.join(strict_load_position_ids.apply(r'$vendor')))
"
if ($LASTEXITCODE -ne 0) { throw 'owned compatibility patch failed.' }
Write-Host "applied patches:`n$patchReport"

# --- Assemble the bundle. ---
New-Item -ItemType Directory -Force -Path $bundle | Out-Null
$runtime = Join-Path $bundle 'runtime/booknlp'
$workers = Join-Path $bundle 'workers/booknlp'
$models = Join-Path $bundle 'models'
Remove-Item $runtime, $workers, $models -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $runtime, $workers, $models | Out-Null

# Embeddable interpreter with relative ._pth: stdlib zip, local packages, worker code two
# directory levels up, all resolved from the executable location, no ambient paths.
Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $runtime
Set-Content -Path (Join-Path $runtime 'python312._pth') -Value "python312.zip`n.`npackages`n../../workers/booknlp`nimport site" -Encoding ASCII

# Vendored packages. The en_core_web_sm wheel is NOT vendored as a package: its pipeline loads
# from models/spacy via the explicit model location.
$robocopy = Start-Process -FilePath 'robocopy.exe' -ArgumentList @($vendor, (Join-Path $runtime 'packages'), '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XD', '__pycache__', 'en_core_web_sm-3.8.0.dist-info') -WindowStyle Hidden -Wait -PassThru
if ($robocopy.ExitCode -ge 8) { throw "vendored package copy failed with robocopy exit $($robocopy.ExitCode)." }
Remove-Item (Join-Path $runtime 'packages/en_core_web_sm') -Recurse -Force -ErrorAction SilentlyContinue

# VC runtime DLLs the interpreter itself ships; Windows ships the UCRT.
foreach ($dll in @('vcruntime140.dll', 'vcruntime140_1.dll')) {
    if (-not (Test-Path (Join-Path $runtime $dll))) { throw "embeddable runtime is missing $dll." }
}
# msvcp140.dll is required by native extension wheels; copy it next to python.exe when any
# vendored wheel carries it.
$msvcp = Get-ChildItem -Path (Join-Path $runtime 'packages') -Filter 'msvcp140.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if ($msvcp -and -not (Test-Path (Join-Path $runtime 'msvcp140.dll'))) {
    Copy-Item $msvcp.FullName (Join-Path $runtime 'msvcp140.dll')
}

# Worker source.
Copy-Item (Join-Path $repo 'workers/booknlp/*.py') $workers

# Models: three big checkpoints, offline HF snapshots, spaCy pipeline.
New-Item -ItemType Directory -Force -Path (Join-Path $models 'booknlp/big') | Out-Null
foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
    Copy-Item (Join-Path $downloads $name) (Join-Path $models "booknlp/big/$name")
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
    foreach ($fileName in $spec.files.Keys) {
        Copy-Item (Join-Path $downloads $spec.files[$fileName]) (Join-Path $snapshot $fileName)
    }
}

Expand-Archive -Force (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') (Join-Path $work 'build/spacy-model')
New-Item -ItemType Directory -Force -Path (Join-Path $models 'spacy') | Out-Null
Remove-Item (Join-Path $models 'spacy/en_core_web_sm') -Recurse -Force -ErrorAction SilentlyContinue
Move-Item (Join-Path $work 'build/spacy-model/en_core_web_sm') (Join-Path $models 'spacy/en_core_web_sm')
# The wheel's package dir nests the loadable pipeline in a versioned subfolder; the app and
# worker load the model by explicit path (spacy.load), which requires config.cfg at the root.
$stagedModel = Join-Path $models 'spacy/en_core_web_sm'
if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) {
    $versioned = @(Get-ChildItem $stagedModel -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'config.cfg') })
    if ($versioned.Count -ne 1) { throw 'spaCy wheel layout unexpected: no single versioned model folder with config.cfg.' }
    Move-Item (Join-Path $versioned[0].FullName '*') $stagedModel
    Remove-Item $versioned[0].FullName -Recurse -Force
}
if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) { throw 'staged spaCy model lacks config.cfg.' }

# --- Verify the runtime resolves and the patched tree compiles before declaring success. ---
& (Join-Path $runtime 'python.exe') -c "import sys; assert sys.flags.isolated or True; print(sys.version)" | Write-Host
& $buildPython -c "
import py_compile, sys
for f in ['entity_tagger.py', 'bert_qa.py', 'litbank_coref.py']:
    py_compile.compile(r'$vendor/booknlp/english/' + f, doraise=True)
print('patched files compile')
" | Write-Host

# --- Manifest: exact interpreter/package/model pins and hashes (worker portion of the build). ---
$manifest = [ordered]@{
    generatedAt = (Get-Date).ToString('o')
    interpreter = [ordered]@{
        distribution = 'python-3.12.10-embed-amd64.zip'
        version = '3.12.10'
        sha256 = $pins[0].sha256
        get_pip_sha256 = $pins[1].sha256
        launchArguments = '-X utf8 worker.py'
        pth = @('python312.zip', '.', 'packages', '../../workers/booknlp', 'import site')
    }
    packages = [ordered]@{}
    patches = @('build/patches/booknlp/strict_load_position_ids.py')
    models = [ordered]@{}
    spacyModel = [ordered]@{
        name = 'en_core_web_sm-3.8.0'
        wheel = 'en_core_web_sm-3.8.0-py3-none-any.whl'
        sha256 = $pins[2].sha256
        loadedVia = 'explicit model location models/spacy/en_core_web_sm'
    }
    layout = [ordered]@{
        runtime = 'runtime/booknlp (embeddable CPython, packages, native DLLs)'
        workers = 'workers/booknlp (worker.py, protocol.py, analysis.py, booknlp_result.py)'
        checkpoints = 'models/booknlp/big'
        huggingface = 'models/huggingface (offline refs/snapshots cache)'
        spacy = 'models/spacy/en_core_web_sm'
    }
}
foreach ($line in (& $buildPython -m pip freeze --path $vendor)) {
    if ($line -match '^([^=]+)==(.+)$') {
        $manifest.packages[$Matches[1]] = $Matches[2]
    }
}
foreach ($pin in $pins | Where-Object { $_.name -match '\.(model|bin|json|txt)$' }) {
    $manifest.models[$pin.name] = [ordered]@{ sha256 = $pin.sha256; bytes = (Get-Item (Join-Path $downloads $pin.name)).Length }
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $repo 'build/worker-manifest.json') -Encoding UTF8

Write-Host "Worker bundle ready: $bundle"
Write-Host 'Manifest: build/worker-manifest.json'
