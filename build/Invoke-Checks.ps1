<#
.SYNOPSIS
    Contained build/check/publish runner for StoneText.

.DESCRIPTION
    Every tool child runs with its caches, temp, and home redirected into the repository's
    disposable .work root, set BEFORE any tool runs. Run this script from a background or hidden
    CLI so nothing ever steals focus from the user's active window.

    Modes:
      Verify  - restore, build, format verification, full regression suite (default)
      Publish - self-contained win-x64 folder publish into .work/release/StoneText-win-x64

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify
#>
[CmdletBinding()]
param(
    [ValidateSet('Verify', 'Publish')]
    [string]$Mode = 'Verify'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo '.work'

# --- Containment: every tool environment variable is set before the first child runs. ---
$temp = Join-Path $work 'tmp'
$nuget = Join-Path $work 'nuget'
$env:TEMP = $temp
$env:TMP = $temp
$env:DOTNET_CLI_HOME = Join-Path $work 'dotnet-home'
$env:NUGET_PACKAGES = $nuget
$env:NUGET_HTTP_CACHE_PATH = Join-Path $work 'nuget-http'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
foreach ($directory in @($temp, $nuget, (Join-Path $work 'dotnet-home'), (Join-Path $work 'checks'))) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$solution = Join-Path $repo 'StoneText.slnx'

function Invoke-Step {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "==> $Name"
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Name' failed with exit code $LASTEXITCODE."
    }
}

$sdkActual = (& dotnet --version)
Write-Host "dotnet SDK: $sdkActual (pinned $($manifest.sdkVersion))"

if ($Mode -eq 'Publish') {
    if ($sdkActual -ne $manifest.sdkVersion) {
        throw "Pinned SDK $($manifest.sdkVersion) is required for Publish; found $sdkActual."
    }
    $release = Join-Path $repo $manifest.output
    Invoke-Step 'publish' {
        # A stale release folder must never masquerade as a fresh publish: wipe it first
        # (dotnet publish has no --no-incremental switch).
        if (Test-Path $release) { Remove-Item $release -Recurse -Force }
        & dotnet publish (Join-Path $repo 'src/StoneText.App') `
            -c $manifest.configuration `
            -r $manifest.runtimeIdentifier `
            --self-contained true `
            "-p:RuntimeFrameworkVersion=$($manifest.runtimeVersion)" `
            -o $release
    }
    $exe = Join-Path $release 'StoneText.exe'
    if (-not (Test-Path $exe)) {
        throw "Publish did not produce $exe."
    }

    # --- Worker bundle: the published app must carry its complete offline Python runtime. ---
    $bundle = Join-Path $work 'worker-bundle'
    $bundleRuntime = Join-Path $bundle 'runtime/booknlp'
    $manifestPath = Join-Path $PSScriptRoot 'worker-manifest.json'
    if (-not (Test-Path (Join-Path $bundleRuntime 'python.exe'))) {
        throw "Worker bundle runtime is missing at $bundleRuntime. Run: powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/Invoke-WorkerBundle.ps1"
    }
    if (-not (Test-Path $manifestPath)) {
        throw "Worker bundle manifest is missing: $manifestPath. Run build/Invoke-WorkerBundle.ps1 to produce it."
    }
    $workerManifest = Get-Content $manifestPath -Raw | ConvertFrom-Json

    Invoke-Step 'verify-worker-bundle' {
        # .NET SHA256 directly: Get-FileHash is a module function absent from stripped shells.
        # Pins are matched by length + SHA-256 rather than by file name: the bundle ships the
        # Hugging Face snapshots under their hub cache names, not the build-download names.
        $sha256 = [System.Security.Cryptography.SHA256]::Create()
        try {
            $modelFiles = @(Get-ChildItem (Join-Path $bundle 'models') -Recurse -File)
            foreach ($property in $workerManifest.models.PSObject.Properties) {
                $pin = $property.Value
                $candidates = @($modelFiles | Where-Object { $_.Length -eq $pin.bytes })
                $matched = 0
                foreach ($candidate in $candidates) {
                    $actualHash = ([System.BitConverter]::ToString($sha256.ComputeHash([System.IO.File]::ReadAllBytes($candidate.FullName)))).Replace('-', '').ToLowerInvariant()
                    if ($actualHash -eq $pin.sha256) { $matched++ }
                }
                if ($matched -lt 1) {
                    throw "pinned model artifact $($property.Name) (sha256 $($pin.sha256), $($pin.bytes) bytes) is not present in the bundle. Identical pinned artifacts (the two BERT vocabs are byte-identical) may legitimately match more than one snapshot file."
                }
            }
        } finally {
            $sha256.Dispose()
        }
        $packages = Join-Path $bundleRuntime 'packages'
        foreach ($property in $workerManifest.packages.PSObject.Properties) {
            # dist-info directory names use the normalized distribution name (hyphens -> underscores).
            $distInfo = Join-Path $packages ("{0}-{1}.dist-info" -f ($property.Name -replace '-', '_'), $property.Value)
            if (-not (Test-Path $distInfo)) {
                throw "pinned package $($property.Name) $($property.Value) is not vendored at $distInfo."
            }
        }
        # Owned compatibility patches must be present in the shipped tree; a missing marker means
        # the strict-load fix was lost and the checkpoints would fail to load.
        foreach ($markerTarget in @(
                    'booknlp/english/entity_tagger.py',
                    'booknlp/english/bert_qa.py',
                    'booknlp/english/litbank_coref.py')) {
            $patched = Join-Path $packages $markerTarget
            if (-not (Test-Path $patched)) { throw "patch target missing from the bundle: $markerTarget" }
            $marker = Select-String -Path $patched -Pattern 'StoneText owned patch (build/patches/booknlp)' -SimpleMatch -Quiet
            if (-not $marker) {
                throw "owned patch marker missing in $markerTarget; the bundle would fail strict checkpoint loading."
            }
        }
    }

    Invoke-Step 'stage-worker-bundle' {
        # runtime/ and models/ are pinned bundle artifacts staged from the verified bundle.
        # workers/ is tracked repository source: it must be staged from the repo so the
        # release always exercises the current worker code, never a stale bundle-time copy.
        foreach ($area in @('runtime', 'models')) {
            $robocopy = Start-Process -FilePath 'robocopy.exe' `
                -ArgumentList @((Join-Path $bundle $area), (Join-Path $release $area), '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') `
                -WindowStyle Hidden -Wait -PassThru
            if ($robocopy.ExitCode -ge 8) {
                throw "staging the worker bundle area '$area' failed with robocopy exit $($robocopy.ExitCode)."
            }
        }
        $robocopy = Start-Process -FilePath 'robocopy.exe' `
            -ArgumentList @((Join-Path $repo 'workers'), (Join-Path $release 'workers'), '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') `
            -WindowStyle Hidden -Wait -PassThru
        if ($robocopy.ExitCode -ge 8) {
            throw "staging the worker source failed with robocopy exit $($robocopy.ExitCode)."
        }
        foreach ($required in @(
                (Join-Path $release 'runtime/booknlp/python.exe'),
                (Join-Path $release 'workers/booknlp/worker.py'),
                (Join-Path $release 'models/booknlp/big/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'),
                (Join-Path $release 'models/booknlp/big/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'),
                (Join-Path $release 'models/booknlp/big/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'),
                (Join-Path $release 'models/spacy/en_core_web_sm/config.cfg'))) {
            if (-not (Test-Path $required)) { throw "staged release is missing worker asset: $required" }
        }
    }

    Invoke-Step 'verify-self-contained-runtime' {
        # Prove the published runtime resolves every non-OS native dependency app-locally: the
        # loader is restricted to the application directory plus explicit add_dll_directory
        # entries (system32 is out of the search path), then the real production import stack
        # must still load. torch/spacy/tokenizers report versions, giving the shipped pins.
        $proofSource = @'
import ctypes, json, sys
LOAD_LIBRARY_SEARCH_APPLICATION_DIR = 0x200
LOAD_LIBRARY_SEARCH_USER_DIRS = 0x400
if not ctypes.windll.kernel32.SetDefaultDllDirectories(
        LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS):
    raise SystemExit("SetDefaultDllDirectories failed")
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
}
print(json.dumps(info))
'@
        $proofFile = Join-Path $work 'tmp/self-containment-proof.py'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $proofFile) | Out-Null
        Set-Content -Path $proofFile -Value $proofSource -Encoding UTF8
        $env:HF_HUB_OFFLINE = '1'
        $env:TRANSFORMERS_OFFLINE = '1'
        $proof = & (Join-Path $release 'runtime/booknlp/python.exe') $proofFile 2> (Join-Path $work 'tmp/self-containment-proof.err')
        if ($LASTEXITCODE -ne 0 -or -not $proof) {
            $stderr = Get-Content (Join-Path $work 'tmp/self-containment-proof.err') -Raw -ErrorAction SilentlyContinue
            throw "the published runtime failed the non-OS native dependency check (system32 excluded from DLL search): $stderr"
        }
        Write-Host "runtime self-containment: $proof"
        @{
            stagedAt = (Get-Date).ToString('o')
            manifest = $manifestPath
            bundle = $bundle
            release = $release
            runtime = ($proof | ConvertFrom-Json)
        } | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $work 'checks/worker-bundle-staging.json') -Encoding UTF8
    }

    Write-Host "Publish complete: $release"
    exit 0
}

Invoke-Step 'restore' { & dotnet restore $solution }
Invoke-Step 'build' { & dotnet build $solution -c Debug --no-restore }
Invoke-Step 'format' { & dotnet format $solution --verify-no-changes --no-restore }
Invoke-Step 'test' {
    & dotnet test $solution -c Debug --no-build `
        --logger "trx;LogFileName=results.trx" `
        --results-directory (Join-Path $work 'checks')
}
Write-Host "All checks passed. Results: $(Join-Path $work 'checks')"
