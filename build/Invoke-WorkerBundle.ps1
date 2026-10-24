<#
.SYNOPSIS
    Builds the pinned BookNLP worker bundle under .work/worker-bundle and emits build/worker-manifest.json.

.DESCRIPTION
    Build-time acquisition only: every download lands in .work/downloads and is hash-checked
    against the pins below; every wheel resolves from PyPI into .work/build/vendor with caches
    redirected into .work. The released application performs zero downloads at runtime.

    Every child process runs through build/ProcessRunner.ps1 with a finite wall-clock deadline
    and kill-on-close job ownership: deadline expiry terminates the whole process tree and is a
    named failure.

    Output layout mirrors the portable <APP> folder:
      .work/worker-bundle/runtime/booknlp/     embeddable CPython + vendored packages (+ ._pth)
      .work/worker-bundle/workers/booknlp/     worker source
      .work/worker-bundle/models/booknlp/big/  three big checkpoints
      .work/worker-bundle/models/huggingface/  pinned offline HF snapshots
      .work/worker-bundle/models/spacy/        en_core_web_sm pipeline extracted from its wheel
      .work/worker-bundle/runtime/edge/        embeddable CPython + vendored edge-tts (+ ._pth)
      .work/worker-bundle/workers/edge/        Edge worker source

    Owned narrow compatibility patches from build/patches/booknlp are applied to the vendored
    BookNLP copy; each patch verifies its target snippet matches exactly once.

    Pass -CleanVendor to discard .work/build/vendor before resolving, e.g. after a resolution
    pulled unwanted distributions that pip --target would otherwise keep in the tree.

    The manifest pins every shipped asset at its exact production-relative path with bytes and
    SHA-256 (interpreter, ._pth, package RECORDs, patched files, checkpoints, HF snapshot files,
    the spaCy pipeline tree). "Anywhere hash-match" is never accepted: a pin is satisfied only
    by the pinned content at the pinned path.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-WorkerBundle.ps1
#>
[CmdletBinding()]
param(
    [switch]$ForceResolve,

    # Drops the vendored .work/build/vendor tree before resolving. pip install --target never
    # uninstalls distributions an earlier resolution left behind, so a re-resolve into a used
    # tree silently keeps unwanted extras; a clean re-resolve must start from an empty tree.
    # Removal is limited to this build-time, untracked .work path - never repo source.
    [switch]$CleanVendor
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo '.work'
$downloads = Join-Path $work 'downloads'
$vendor = Join-Path $work 'build/vendor'
$bundle = Join-Path $work 'worker-bundle'

. (Join-Path $PSScriptRoot 'ProcessRunner.ps1')

# --- Containment before any child runs. ---
foreach ($directory in @($work, (Join-Path $work 'tmp'), $downloads, $vendor, (Join-Path $work 'cache/pip'))) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}
if ($CleanVendor) {
    Write-Host 'removing .work/build/vendor (clean vendored resolve requested)'
    Remove-Item $vendor -Recurse -Force
    New-Item -ItemType Directory -Force -Path $vendor | Out-Null
}
$env:TEMP = Join-Path $work 'tmp'
$env:TMP = $env:TEMP
$env:PIP_CACHE_DIR = Join-Path $work 'cache/pip'
$env:PIP_DISABLE_PIP_VERSION_CHECK = '1'
$env:PIP_NO_COMPILE = '1'
$env:HF_HOME = Join-Path $work 'cache/hf'
$env:PYTHONDONTWRITEBYTECODE = '1'

function Get-FileSha256 {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try
    {
        $stream = [System.IO.File]::OpenRead($Path)
        try
        {
            return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
        }
        finally
        {
            $stream.Dispose()
        }
    }
    finally
    {
        $sha.Dispose()
    }
}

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
    # --- Edge worker bundle: pinned edge-tts and its full dependency closure (wheels only). ---
    @{ name = 'edge_tts-7.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/35/86/3b97d755992777d5a9ca0e45a8ec96cc9858b2d6dd8f65f3f688d60e8709/edge_tts-7.3.1-py3-none-any.whl';; sha256 = '2a3c79d6235a7a736d681233823ce5492e829b43eb47beae49aa181237a8f9a4' }
    @{ name = 'aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ae/ce/1f08114679d49655b30a6e0a29858375c94b82c1de1a0bd0a20c2fee8b02/aiohttp-3.14.5-cp312-cp312-win_amd64.whl';; sha256 = '2cc38a4f2b516bef1714e690df87a0e043faf1a7693c82d860091684453d5111' }
    @{ name = 'aiohappyeyeballs-2.7.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/43/1947f06babed6b3f1d7f38b0c767f52df66bfb2bc10b468c4a7de9eceff2/aiohappyeyeballs-2.7.1-py3-none-any.whl';; sha256 = '9243213661e29250eb41368e5daa826fc017156c3b8a11440826b2e3ed376472' }
    @{ name = 'aiosignal-1.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fb/76/641ae371508676492379f16e2fa48f4e2c11741bd63c48be4b12a6b09cba/aiosignal-1.4.0-py3-none-any.whl';; sha256 = '053243f8b92b990551949e63930a839ff0cf0b0ebbe0597b0f3fb19e1a0fe82e' }
    @{ name = 'attrs-26.1.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/64/b4/17d4b0b2a2dc85a6df63d1157e028ed19f90d4cd97c36717afef2bc2f395/attrs-26.1.0-py3-none-any.whl';; sha256 = 'c647aa4a12dfbad9333ca4e71fe62ddc36f4e63b2d260a37a8b83d2f043ac309' }
    @{ name = 'certifi-2026.10.19-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c4/51/29046e48f693c54e5b7412216d447a1d8362c9653148d98c02cdf65fa733/certifi-2026.10.19-py3-none-any.whl';; sha256 = '42d35340cc5b9ba78e818ddbff0c5b1c2b779de448a340fd1b989f5fa8670e1b' }
    @{ name = 'frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b8/af/38e51a553dd66eb064cdf193841f16f077585d4d28394c2fa6235cb41765/frozenlist-1.8.0-cp312-cp312-win_amd64.whl';; sha256 = '34187385b08f866104f0c0617404c8eb08165ab1272e884abc89c112e9c00746' }
    @{ name = 'idna-3.20-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/a2/bb081bab032533a855d44de1d56f8e8426114ff1ba5d1f07a438a0a654f8/idna-3.20-py3-none-any.whl';; sha256 = 'ab7ae7122974553370f0bdb919e1a960b2cd1bc1ef0276416d896db81c14582c' }
    @{ name = 'multidict-7.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/61/0a/11240e5e7d2e986e288f4a6090f569ad00225b7c2c513d4096b36643f9ab/multidict-7.1.0-cp312-cp312-win_amd64.whl';; sha256 = '10202ba98cfb3f7eb60da7ca87a2c458a69b7d0d6e4d4388cd6773ebbce89085' }
    @{ name = 'propcache-0.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/7b/6e8ef26f6d510a7916064fec68d55fcbfbdf7eb01e377480d66a122152d8/propcache-0.5.4-cp312-cp312-win_amd64.whl';; sha256 = '98914de2c4d7f0f9f4a8c6ea4bf05841f4175796941e3ef7d47eb718f22311fb' }
    @{ name = 'tabulate-0.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/55/db07de81b5c630da5cbf5c7df646580ca26dfaefa593667fc6f2fe016d2e/tabulate-0.10.0-py3-none-any.whl';; sha256 = 'f0b0622e567335c8fabaaa659f1b33bcb6ddfe2e496071b743aa113f8774f2d3' }
    @{ name = 'typing_extensions-4.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/49/d3/b8441a820a491ddfc024b0b0cf0393375b75ea13866d9c66727e54c2fc80/typing_extensions-4.16.0-py3-none-any.whl';; sha256 = '481caa481374e813c1b176ada14e97f1f67a4539ce9cfeb3f350d78d6370c2e8' }
    @{ name = 'yarl-1.25.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/bb/cc/51a7b4abf4ac593b8e7eb3794b28e5a35ae26eed8bc04787628d215af82f/yarl-1.25.1-cp312-cp312-win_amd64.whl';; sha256 = '7d575b54cb3863ef9bc290ea4b009999d55dc237326131e4853cf33e888fee03' }
)

function Get-PinnedArtifact {
    param([hashtable]$Pin)
    $path = Join-Path $downloads $Pin.name
    if (-not (Test-Path $path)) {
        Write-Host "downloading $($Pin.name)"
        # --max-time is the supplementary in-tool limit; the runner owns the hard deadline.
        $curl = Invoke-TreeProcess -FilePath 'curl.exe' `
            -ArgumentList @('-L', '--fail', '--silent', '--show-error', '--max-time', '1800', '-o', "$path.part", $Pin.url) `
            -WorkingDirectory $downloads -DeadlineSeconds 1860
        if ($curl.ExitCode -ne 0) { throw "download of $($Pin.name) failed with curl exit $($curl.ExitCode)." }
        Move-Item "$path.part" $path
    }
    $hash = Get-FileSha256 $path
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
    $bootstrap = Invoke-TreeProcess -FilePath $buildPython -ArgumentList (Join-Path $downloads 'get-pip.py') `
        -WorkingDirectory (Join-Path $work 'python/build') -DeadlineSeconds 1800 `
        -StdoutFile (Join-Path $work 'tmp/get-pip.out') -StderrFile (Join-Path $work 'tmp/get-pip.err')
    if ($bootstrap.ExitCode -ne 0) { throw "pip bootstrap failed (exit $($bootstrap.ExitCode)): $($bootstrap.StdErr)" }
    Get-Content (Join-Path $work 'tmp/get-pip.out') -Tail 1 | Write-Host
}

# --- Vendored packages: pinned set without BookNLP's never-imported tensorflow dependency. ---
# booknlp==1.0.8 is deliberately NOT resolved with dependencies here: its own package metadata
# requires tensorflow (>=1.15), which drags the whole TensorFlow/Keras stack (tensorflow, keras,
# grpcio, h5py, ... 18 extra distributions) into the offline bundle. BookNLP never imports
# tensorflow; booknlp itself is vendored with --no-deps by the install below.
$packagePins = @(
    'spacy>=3.8,<3.9'
    'syntok==1.4.4'
    'torch==2.14.1'
    'transformers==5.20.2'
    'tokenizers==0.23.3'
    'numpy==2.5.4'
    'setuptools<81'  # booknlp imports pkg_resources, removed in setuptools >= 81
)
if ($ForceResolve -or -not (Test-Path (Join-Path $vendor 'booknlp'))) {
    Write-Host 'resolving vendored packages into .work/build/vendor'
    $resolve = Invoke-TreeProcess -FilePath $buildPython -ArgumentList (@('-m', 'pip', 'install', '--target', $vendor) + $packagePins) `
        -WorkingDirectory $work -DeadlineSeconds 3600 `
        -StdoutFile (Join-Path $work 'tmp/pip-resolve.out') -StderrFile (Join-Path $work 'tmp/pip-resolve.err')
    if ($resolve.ExitCode -ne 0) { throw "vendored package resolution failed (exit $($resolve.ExitCode)): $($resolve.StdErr)" }
    Get-Content (Join-Path $work 'tmp/pip-resolve.out') -Tail 3 | Write-Host
    $booknlpInstall = Invoke-TreeProcess -FilePath $buildPython `
        -ArgumentList @('-m', 'pip', 'install', '--no-deps', '--target', $vendor, 'booknlp==1.0.8', (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl')) `
        -WorkingDirectory $work -DeadlineSeconds 900 `
        -StdoutFile (Join-Path $work 'tmp/pip-booknlp.out') -StderrFile (Join-Path $work 'tmp/pip-booknlp.err')
    if ($booknlpInstall.ExitCode -ne 0) { throw "booknlp/spacy-model install failed (exit $($booknlpInstall.ExitCode)): $($booknlpInstall.StdErr)" }
    Get-Content (Join-Path $work 'tmp/pip-booknlp.out') -Tail 3 | Write-Host
}

# Duplicate distributions: pip can leave two versions of one distribution in a --target tree
# (here setuptools<81 next to a dependency-pulled newer one), where the later install
# overwrote the shared files and the earlier dist-info RECORD no longer describes the tree.
# Keep only the newest dist-info per distribution: its RECORD is the one that matches the
# shipped content, and every dependency stays represented exactly once.
foreach ($group in @(Get-ChildItem $vendor -Directory -Filter '*.dist-info' |
        Group-Object { ($_.Name -replace '\.dist-info$', '') -replace '-[^-]+$', '' })) {
    if ($group.Count -le 1) { continue }
    $keep = $group.Group | Sort-Object Name | Select-Object -Last 1
    foreach ($stale in @($group.Group | Where-Object { $_.FullName -ne $keep.FullName })) {
        Write-Host "removing stale dist-info $($stale.Name) (superseded by $($keep.Name))"
        Remove-Item $stale.FullName -Recurse -Force
    }
}

# --- Owned narrow compatibility patches, each verified against its exact target. ---
$patchTargets = @('booknlp/english/entity_tagger.py', 'booknlp/english/bert_qa.py', 'booknlp/english/litbank_coref.py')
$patchRun = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @('-c', @"
import sys
sys.path.insert(0, r'$repo/build/patches/booknlp')
import strict_load_position_ids
print('\n'.join(strict_load_position_ids.apply(r'$vendor')))
"@) `
    -WorkingDirectory $work -DeadlineSeconds 600 `
    -StdoutFile (Join-Path $work 'tmp/patch.out') -StderrFile (Join-Path $work 'tmp/patch.err')
if ($patchRun.ExitCode -ne 0) { throw "owned compatibility patch failed (exit $($patchRun.ExitCode)): $($patchRun.StdErr)" }
Write-Host "applied patches:`n$(Get-Content (Join-Path $work 'tmp/patch.out') -Raw)"

# --- Assemble the bundle. ---
New-Item -ItemType Directory -Force -Path $bundle | Out-Null
$runtime = Join-Path $bundle 'runtime/booknlp'
$workers = Join-Path $bundle 'workers/booknlp'
$models = Join-Path $bundle 'models'
Remove-Item $runtime, $workers, $models -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $runtime, $workers, $models | Out-Null

# Embeddable interpreter with relative ._pth: stdlib zip, local packages, worker code two
# directory levels up, all resolved from the executable location. NO "import site" line: site is
# never imported, so no user-site, no ambient site-packages, and -I on launch ignores PYTHON*
# environment variables as a second wall.
$pthLines = @('python312.zip', '.', 'packages', '../../workers/booknlp')
Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $runtime
Set-Content -Path (Join-Path $runtime 'python312._pth') -Value ($pthLines -join "`n") -Encoding ASCII

# Vendored packages. The en_core_web_sm wheel is NOT vendored as a package: its pipeline loads
# from models/spacy via the explicit model location.
$robocopy = Invoke-TreeProcess -FilePath 'robocopy.exe' `
    -ArgumentList @($vendor, (Join-Path $runtime 'packages'), '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XD', '__pycache__', 'en_core_web_sm-3.8.0.dist-info') `
    -WorkingDirectory $work -DeadlineSeconds 1800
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

# Worker source. The shared protocol source is vendored into each worker tree under the name
# its imports use: workers/shared/protocol.py is the only editable source, each shipped copy is
# a build output.
Copy-Item (Join-Path $repo 'workers/booknlp/*.py') $workers
Copy-Item (Join-Path $repo 'workers/shared/protocol.py') $workers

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

# Fresh extraction state: a stale .work/build/spacy-model from an earlier run mixes old files
# into the wheel layout and breaks the flatten step.
Remove-Item (Join-Path $work 'build/spacy-model') -Recurse -Force -ErrorAction SilentlyContinue
Expand-Archive -Force (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') (Join-Path $work 'build/spacy-model')
New-Item -ItemType Directory -Force -Path (Join-Path $models 'spacy') | Out-Null
Remove-Item (Join-Path $models 'spacy/en_core_web_sm') -Recurse -Force -ErrorAction SilentlyContinue
Move-Item (Join-Path $work 'build/spacy-model/en_core_web_sm') (Join-Path $models 'spacy/en_core_web_sm')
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

# --- Edge worker bundle: pinned edge-tts vendored into its own isolated runtime. ---
$vendorEdge = Join-Path $work 'build/vendor-edge'
New-Item -ItemType Directory -Force -Path $vendorEdge | Out-Null
# Fully pinned resolve: every wheel is hash-checked in $pins and installed --no-index from
# .work/downloads, so the vendored tree reproduces from the pinned artifacts alone.
$edgePackagePins = @(
    'edge-tts==7.3.1'
    'aiohttp==3.14.5'
    'aiohappyeyeballs==2.7.1'
    'aiosignal==1.4.0'
    'attrs==26.1.0'
    'certifi==2026.10.19'
    'frozenlist==1.8.0'
    'idna==3.20'
    'multidict==7.1.0'
    'propcache==0.5.4'
    'tabulate==0.10.0'
    'typing-extensions==4.16.0'
    'yarl==1.25.1'
)
if ($ForceResolve -or -not (Test-Path (Join-Path $vendorEdge 'edge_tts'))) {
    Write-Host 'resolving vendored edge packages into .work/build/vendor-edge'
    $edgeResolve = Invoke-TreeProcess -FilePath $buildPython `
        -ArgumentList (@('-m', 'pip', 'install', '--no-index', '--find-links', $downloads, '--target', $vendorEdge) + $edgePackagePins) `
        -WorkingDirectory $work -DeadlineSeconds 900 `
        -StdoutFile (Join-Path $work 'tmp/pip-edge.out') -StderrFile (Join-Path $work 'tmp/pip-edge.err')
    if ($edgeResolve.ExitCode -ne 0) { throw "edge vendored package resolution failed (exit $($edgeResolve.ExitCode)): $($edgeResolve.StdErr)" }
    Get-Content (Join-Path $work 'tmp/pip-edge.out') -Tail 3 | Write-Host
}

# Owned narrow output-format patch: selects the native audio-24khz-96kbitrate-mono-mp3
# output (format string, bitrate constant, dependent arithmetic/comments) and nothing else.
$edgePatchRun = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @('-c', @"
import sys
sys.path.insert(0, r'$repo/build/patches/edge')
import select_96kbps_output
print('\n'.join(select_96kbps_output.apply(r'$vendorEdge')))
"@) `
    -WorkingDirectory $work -DeadlineSeconds 300 `
    -StdoutFile (Join-Path $work 'tmp/patch-edge.out') -StderrFile (Join-Path $work 'tmp/patch-edge.err')
if ($edgePatchRun.ExitCode -ne 0) { throw "owned edge output-format patch failed (exit $($edgePatchRun.ExitCode)): $($edgePatchRun.StdErr)" }
Write-Host "applied edge patches:`n$(Get-Content (Join-Path $work 'tmp/patch-edge.out') -Raw)"

# Assemble runtime/edge and workers/edge beside the BookNLP bundle; the production-relative
# layout mirrors the portable app folder.
$edgeRuntime = Join-Path $bundle 'runtime/edge'
$edgeWorkers = Join-Path $bundle 'workers/edge'
Remove-Item $edgeRuntime, $edgeWorkers -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $edgeRuntime, $edgeWorkers | Out-Null
$edgePthLines = @('python312.zip', '.', 'packages', '../../workers/edge')
Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $edgeRuntime
Set-Content -Path (Join-Path $edgeRuntime 'python312._pth') -Value ($edgePthLines -join "`n") -Encoding ASCII
$edgeRobocopy = Invoke-TreeProcess -FilePath 'robocopy.exe' `
    -ArgumentList @($vendorEdge, (Join-Path $edgeRuntime 'packages'), '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XD', '__pycache__') `
    -WorkingDirectory $work -DeadlineSeconds 600
if ($edgeRobocopy.ExitCode -ge 8) { throw "edge vendored package copy failed with robocopy exit $($edgeRobocopy.ExitCode)." }
foreach ($dll in @('vcruntime140.dll', 'vcruntime140_1.dll')) {
    if (-not (Test-Path (Join-Path $edgeRuntime $dll))) { throw "edge embeddable runtime is missing $dll." }
}
$edgeMsvcp = Get-ChildItem -Path (Join-Path $edgeRuntime 'packages') -Filter 'msvcp140.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if ($edgeMsvcp -and -not (Test-Path (Join-Path $edgeRuntime 'msvcp140.dll'))) {
    Copy-Item $edgeMsvcp.FullName (Join-Path $edgeRuntime 'msvcp140.dll')
}
Copy-Item (Join-Path $repo 'workers/edge/*.py') $edgeWorkers
Copy-Item (Join-Path $repo 'workers/shared/protocol.py') $edgeWorkers

# The patched vendored tree must compile before the bundle is declared done.
$edgeCompileRun = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @('-c', @"
import py_compile
files = [
    r'$edgeWorkers/worker.py',
    r'$edgeWorkers/protocol.py',
    r'$vendorEdge/edge_tts/communicate.py',
    r'$vendorEdge/edge_tts/constants.py',
]
for f in files:
    py_compile.compile(f, doraise=True)
print('edge patched tree compiles: %d files' % len(files))
"@) `
    -WorkingDirectory $work -DeadlineSeconds 300 `
    -StdoutFile (Join-Path $work 'tmp/compile-edge.out') -StderrFile (Join-Path $work 'tmp/compile-edge.err')
if ($edgeCompileRun.ExitCode -ne 0) { throw "patched edge files do not compile (exit $($edgeCompileRun.ExitCode)): $($edgeCompileRun.StdErr)" }
Write-Host (Get-Content (Join-Path $work 'tmp/compile-edge.out') -Raw)

# The edge runtime must boot isolated (-I + ._pth, no site) and pass the worker's stdlib
# frame-walk self-check: no network, no models.
$edgeSelfCheck = Invoke-TreeProcess -FilePath (Join-Path $edgeRuntime 'python.exe') `
    -ArgumentList @('-I', '-X', 'utf8', (Join-Path $edgeWorkers 'worker.py'), '--self-check') `
    -WorkingDirectory $work -DeadlineSeconds 300 `
    -StdoutFile (Join-Path $work 'tmp/edge-self-check.out') -StderrFile (Join-Path $work 'tmp/edge-self-check.err')
if ($edgeSelfCheck.ExitCode -ne 0) { throw "edge worker self-check failed (exit $($edgeSelfCheck.ExitCode)): $($edgeSelfCheck.StdErr)" }
Write-Host (Get-Content (Join-Path $work 'tmp/edge-self-check.out') -Raw)
$edgePatchTargets = @('edge_tts/communicate.py', 'edge_tts/constants.py')

# --- Runtime isolation probe: strict, hostile, and contained in .work. ---
# The shipped interpreter must boot without site, refuse a user-site sentinel placed where the
# Windows user site would live (APPDATA redirected into .work for the probe), and refuse a
# PYTHONPATH module; sys.path may contain only bundle-owned locations.
$probeRoot = Join-Path $work 'probe/user-site-hostile'
Remove-Item $probeRoot -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Join-Path $probeRoot 'Python/Python312/site-packages'), (Join-Path $probeRoot 'pythonpath-hostile') | Out-Null
Set-Content -Path (Join-Path $probeRoot 'Python/Python312/site-packages/sentinel.py') -Value "raise SystemExit('ambient user-site sentinel was imported')" -Encoding ASCII
Set-Content -Path (Join-Path $probeRoot 'pythonpath-hostile/hostile_mod.py') -Value "raise SystemExit('PYTHONPATH sentinel was imported')" -Encoding ASCII
$probeSource = @'
import json, os, sys
info = {
    "isolated": bool(sys.flags.isolated),
    "site_imported": "site" in sys.modules,
    "executable_dir": os.path.dirname(os.path.abspath(sys.executable)),
    "path": sys.path,
}
for hostile in ("sentinel", "hostile_mod"):
    try:
        __import__(hostile)
        info[hostile] = "IMPORTED"
    except ImportError:
        info[hostile] = "blocked"
print(json.dumps(info))
'@
$probeFile = Join-Path $work 'tmp/isolation-probe.py'
Set-Content -Path $probeFile -Value $probeSource -Encoding UTF8
$savedAppData = $env:APPDATA
$savedPythonPath = $env:PYTHONPATH
try {
    $env:APPDATA = $probeRoot
    $env:PYTHONPATH = Join-Path $probeRoot 'pythonpath-hostile'
    $probe = Invoke-TreeProcess -FilePath (Join-Path $runtime 'python.exe') -ArgumentList @('-I', $probeFile) `
        -WorkingDirectory $repo -DeadlineSeconds 300 `
        -StdoutFile (Join-Path $work 'tmp/isolation-probe.out') -StderrFile (Join-Path $work 'tmp/isolation-probe.err')
} finally {
    $env:APPDATA = $savedAppData
    $env:PYTHONPATH = $savedPythonPath
}
if ($probe.ExitCode -ne 0) { throw "runtime isolation probe failed (exit $($probe.ExitCode)): $($probe.StdErr)" }
$probeInfo = Get-Content (Join-Path $work 'tmp/isolation-probe.out') -Raw | ConvertFrom-Json
if (-not $probeInfo.isolated) { throw 'runtime isolation probe: sys.flags.isolated is false; the interpreter is not isolated.' }
if ($probeInfo.site_imported) { throw 'runtime isolation probe: site was imported; ambient site resolution is active.' }
if ($probeInfo.sentinel -ne 'blocked') { throw "runtime isolation probe: the user-site sentinel was $($probeInfo.sentinel)." }
if ($probeInfo.hostile_mod -ne 'blocked') { throw "runtime isolation probe: the PYTHONPATH module was $($probeInfo.hostile_mod)." }
# sys.path must carry only bundle-owned locations: the interpreter resolves everything from the
# app folder (runtime dir plus the sibling workers tree the ._pth names).
$bundleRoot = (Get-Item $bundle).FullName.TrimEnd('\')
foreach ($entry in @($probeInfo.path)) {
    if (-not $entry) { continue }
    $resolved = (Resolve-Path -LiteralPath $entry -ErrorAction SilentlyContinue)
    $full = if ($resolved) { $resolved.Path } else { $entry }
    $normalized = $full.TrimEnd('\')
    $owned = $normalized -eq $bundleRoot -or $normalized.StartsWith($bundleRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)
    if (-not $owned) {
        throw "runtime isolation probe: sys.path carries a non-bundle location: $entry"
    }
}
Write-Host "runtime isolation: site not imported, user-site and PYTHONPATH sentinels blocked, sys.path bundle-owned."

# --- Verify the patched tree compiles before declaring success. ---
$compileRun = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @('-c', @"
import py_compile, sys
for f in ['entity_tagger.py', 'bert_qa.py', 'litbank_coref.py']:
    py_compile.compile(r'$vendor/booknlp/english/' + f, doraise=True)
print('patched files compile')
"@) `
    -WorkingDirectory $work -DeadlineSeconds 600 `
    -StdoutFile (Join-Path $work 'tmp/compile.out') -StderrFile (Join-Path $work 'tmp/compile.err')
if ($compileRun.ExitCode -ne 0) { throw "patched vendored files do not compile (exit $($compileRun.ExitCode)): $($compileRun.StdErr)" }
Write-Host (Get-Content (Join-Path $work 'tmp/compile.out') -Raw)

# --- Manifest: exact interpreter/package/model pins and hashes (worker portion of the build). ---
# Every shipped asset is pinned at its exact production-relative path (bytes + SHA-256) in the
# top-level "pins" array; the published app and the C# runtime verify exactly those paths.
$manifestPins = [System.Collections.Generic.List[object]]::new()
function Add-ManifestPin {
    param([string]$Path, [string]$File, [string]$What)
    $item = Get-Item $File
    $manifestPins.Add([ordered]@{
        path = $Path
        bytes = $item.Length
        sha256 = Get-FileSha256 $File
        what = $What
    })
}

$manifest = [ordered]@{
    generatedAt = (Get-Date).ToString('o')
    interpreter = [ordered]@{
        distribution = 'python-3.12.10-embed-amd64.zip'
        version = '3.12.10'
        sha256 = $pins[0].sha256
        get_pip_sha256 = $pins[1].sha256
        launchArguments = '-I -X utf8 worker.py'
        pth = $pthLines
        pythonExePath = 'runtime/booknlp/python.exe'
        pythonExeSha256 = Get-FileSha256 (Join-Path $runtime 'python.exe')
        pythonExeBytes = (Get-Item (Join-Path $runtime 'python.exe')).Length
        pthPath = 'runtime/booknlp/python312._pth'
    }
    packages = [ordered]@{}
    edgePackages = [ordered]@{}
    edge = [ordered]@{
        provider = 'edge'
        distribution = 'edge-tts==7.3.1'
        outputFormat = 'audio-24khz-96kbitrate-mono-mp3'
        outputPatch = 'build/patches/edge/select_96kbps_output.py'
        launchArguments = '-I -X utf8 worker.py'
        pth = $edgePthLines
        pythonExePath = 'runtime/edge/python.exe'
        pythonExeSha256 = Get-FileSha256 (Join-Path $edgeRuntime 'python.exe')
        pythonExeBytes = (Get-Item (Join-Path $edgeRuntime 'python.exe')).Length
        pthPath = 'runtime/edge/python312._pth'
    }
    patches = @(
        [ordered]@{
            source = 'build/patches/booknlp/strict_load_position_ids.py'
            targets = @()
        }
        [ordered]@{
            source = 'build/patches/edge/select_96kbps_output.py'
            targets = @()
        }
    )
    models = [ordered]@{}
    spacyModel = [ordered]@{
        name = 'en_core_web_sm-3.8.0'
        wheel = 'en_core_web_sm-3.8.0-py3-none-any.whl'
        sha256 = $pins[2].sha256
        loadedVia = 'explicit model location models/spacy/en_core_web_sm'
        path = 'models/spacy/en_core_web_sm'
    }
    layout = [ordered]@{
        runtime = 'runtime/booknlp (embeddable CPython, packages, native DLLs)'
        workers = 'workers/booknlp (worker.py, protocol.py, analysis.py, booknlp_result.py)'
        checkpoints = 'models/booknlp/big'
        huggingface = 'models/huggingface (offline refs/snapshots cache)'
        spacy = 'models/spacy/en_core_web_sm'
        edge = 'runtime/edge (embeddable CPython, vendored edge-tts) + workers/edge'
    }
}

# Interpreter pins: the executable and the ._pth are pinned at their production paths.
Add-ManifestPin -Path 'runtime/booknlp/python.exe' -File (Join-Path $runtime 'python.exe') -What 'interpreter python.exe'
Add-ManifestPin -Path 'runtime/booknlp/python312._pth' -File (Join-Path $runtime 'python312._pth') -What 'interpreter ._pth (no import site)'
foreach ($dll in @('vcruntime140.dll', 'vcruntime140_1.dll') + $(if ($msvcp) { @('msvcp140.dll') } else { @() })) {
    Add-ManifestPin -Path "runtime/booknlp/$dll" -File (Join-Path $runtime $dll) -What "native DLL $dll"
}

# Package pins: every vendored distribution pins its dist-info RECORD (exact path, hash, size);
# the publish step deep-verifies the RECORD entries themselves against the shipped tree. The
# map is keyed by the dist-info directory name, which is unique per vendored distribution even
# when two versions of the same package are vendored (e.g. setuptools); a distribution-name key
# would silently drop all but the last version's entry.
foreach ($distInfo in @(Get-ChildItem $vendor -Directory -Filter '*.dist-info' | Sort-Object Name)) {
    if ($distInfo.Name -ieq 'en_core_web_sm-3.8.0.dist-info') { continue }
    $record = Join-Path $distInfo.FullName 'RECORD'
    if (-not (Test-Path $record)) { throw "vendored distribution $($distInfo.Name) has no RECORD." }
    $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
    $distribution = $parts[0..($parts.Count - 2)] -join '-'
    $version = $parts[-1]
    $manifest.packages[$distInfo.Name] = [ordered]@{
        distribution = $distribution
        version = $version
        path = "runtime/booknlp/packages/$($distInfo.Name)"
        recordSha256 = Get-FileSha256 $record
        recordBytes = (Get-Item $record).Length
    }
    Add-ManifestPin -Path "runtime/booknlp/packages/$($distInfo.Name)/RECORD" -File $record -What "package RECORD: $distribution $version"
}

# Owned patch targets: the after-patch file hashes at their production paths.
foreach ($target in $patchTargets) {
    $source = Join-Path $vendor $target
    if (-not (Test-Path $source)) { throw "patch target missing from the vendored tree: $target" }
    $manifest.patches[0].targets += [ordered]@{
        path = "runtime/booknlp/packages/$($target -replace '\\', '/')"
        sha256 = Get-FileSha256 $source
        bytes = (Get-Item $source).Length
    }
    Add-ManifestPin -Path "runtime/booknlp/packages/$target" -File $source -What "owned patched file $target"
}

# Edge interpreter pins: the executable and the ._pth at their production paths.
Add-ManifestPin -Path 'runtime/edge/python.exe' -File (Join-Path $edgeRuntime 'python.exe') -What 'edge interpreter python.exe'
Add-ManifestPin -Path 'runtime/edge/python312._pth' -File (Join-Path $edgeRuntime 'python312._pth') -What 'edge interpreter ._pth (no import site)'
foreach ($dll in @('vcruntime140.dll', 'vcruntime140_1.dll') + $(if ($edgeMsvcp) { @('msvcp140.dll') } else { @() })) {
    Add-ManifestPin -Path "runtime/edge/$dll" -File (Join-Path $edgeRuntime $dll) -What "edge native DLL $dll"
}

# Edge package pins: every vendored edge distribution pins its dist-info RECORD; the publish
# step deep-verifies the RECORD entries against the shipped tree.
foreach ($distInfo in @(Get-ChildItem $vendorEdge -Directory -Filter '*.dist-info' | Sort-Object Name)) {
    $record = Join-Path $distInfo.FullName 'RECORD'
    if (-not (Test-Path $record)) { throw "vendored edge distribution $($distInfo.Name) has no RECORD." }
    $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
    $distribution = $parts[0..($parts.Count - 2)] -join '-'
    $version = $parts[-1]
    $manifest.edgePackages[$distInfo.Name] = [ordered]@{
        distribution = $distribution
        version = $version
        path = "runtime/edge/packages/$($distInfo.Name)"
        recordSha256 = Get-FileSha256 $record
        recordBytes = (Get-Item $record).Length
    }
    Add-ManifestPin -Path "runtime/edge/packages/$($distInfo.Name)/RECORD" -File $record -What "edge package RECORD: $distribution $version"
}

# Edge owned patch targets: the after-patch file hashes at their production paths.
foreach ($target in $edgePatchTargets) {
    $source = Join-Path $vendorEdge $target
    if (-not (Test-Path $source)) { throw "edge patch target missing from the vendored tree: $target" }
    $manifest.patches[1].targets += [ordered]@{
        path = "runtime/edge/packages/$($target -replace '\\', '/')"
        sha256 = Get-FileSha256 $source
        bytes = (Get-Item $source).Length
    }
    Add-ManifestPin -Path "runtime/edge/packages/$target" -File $source -What "edge owned patched file $target"
}

# Model pins: exact production paths, including the HF snapshot layout.
foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
    $manifest.models[$name] = [ordered]@{
        path = "models/booknlp/big/$name"
        sha256 = ($pins | Where-Object { $_['name'] -eq $name })['sha256']
        bytes = (Get-Item (Join-Path $downloads $name)).Length
    }
    Add-ManifestPin -Path "models/booknlp/big/$name" -File (Join-Path $models "booknlp/big/$name") -What "BookNLP checkpoint $name"
}
foreach ($spec in $hfSnapshotSpecs) {
    $repoDirName = "models--" + ($spec.repo -replace '/', '--')
    foreach ($fileName in $spec.files.Keys) {
        $downloadName = $spec.files[$fileName]
        $productionPath = "models/huggingface/hub/$repoDirName/snapshots/$($spec.commit)/$fileName"
        $productionFile = Join-Path (Join-Path (Join-Path (Join-Path $models 'huggingface/hub') $repoDirName) "snapshots/$($spec.commit)") $fileName
        $manifest.models[$downloadName] = [ordered]@{
            path = $productionPath
            sha256 = ($pins | Where-Object { $_['name'] -eq $downloadName })['sha256']
            bytes = (Get-Item (Join-Path $downloads $downloadName)).Length
        }
        Add-ManifestPin -Path $productionPath -File $productionFile -What "HF snapshot $downloadName"
    }
}

# spaCy pipeline pins: every shipped file of the staged model at its exact production path.
foreach ($modelFile in @(Get-ChildItem $stagedModel -Recurse -File | Sort-Object FullName)) {
    $relative = $modelFile.FullName.Substring($stagedModel.Length).TrimStart('\').Replace('\', '/')
    Add-ManifestPin -Path "models/spacy/en_core_web_sm/$relative" -File $modelFile.FullName -What "spaCy pipeline file $relative"
}

$manifest.pins = $manifestPins
$manifest | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $repo 'build/worker-manifest.json') -Encoding UTF8

Write-Host "Worker bundle ready: $bundle ($($manifestPins.Count) pinned production assets)"
Write-Host 'Manifest: build/worker-manifest.json'
