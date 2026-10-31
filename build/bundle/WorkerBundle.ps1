<#
.SYNOPSIS
    Stages the pinned worker bundle into the release folder and verifies it there.

.DESCRIPTION
    One module owns both halves of the bundle contract: the staging pass (hard-linked runtime
    and model assets, copied spaCy tree, worker source, vendored protocol, manifest) and the
    exact-path verification of what landed. build/Invoke-Checks.ps1 publishes the application
    and then calls these functions, so a bundle defect is named by one implementation.

    Verification never trusts the build output a second time: every manifest pin must hold at
    its exact production path in the staged release, every vendored package must match its
    dist-info RECORD, and the shipped interpreter must boot isolated and resolve its whole
    production import stack with the DLL search restricted to the application directory.

    Every per-runtime difference (packages map, ._pth location, patch targets, RECORD skips)
    comes from the spec records in build/bundle/WorkerRuntimes.ps1. This module selects the runtime
    to prove by data, never by name.
#>

. (Join-Path $PSScriptRoot 'WorkerRuntimes.ps1')
. (Join-Path $PSScriptRoot 'PackageRecord.ps1')

# The complete asset list a staged release must carry, as full paths under $Release and derived
# from the spec records and the manifest: never a second hand-written list that can fall out of
# step.
function Get-WorkerBundleRequiredAssets {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] $Specs
    )

    $assets = [System.Collections.Generic.List[string]]::new()
    foreach ($spec in @($Specs)) {
        $assets.Add("runtime/$($spec.Name)/python.exe")
        $assets.Add("$($spec.WorkerSource)/worker.py")
        $assets.Add("$($spec.WorkerSource)/protocol.py")
        $assets.Add([string]$spec.SharedProtocol)
        if ($spec.ContainsKey('WorkerData')) {
            foreach ($dataFile in @($spec.WorkerData)) {
                $assets.Add("$($spec.WorkerSource)/$dataFile")
            }
        }
    }
    foreach ($property in $Manifest.models.PSObject.Properties) {
        $assets.Add([string]$property.Value.path)
    }
    $assets.Add("$($Manifest.spacyModel.path)/config.cfg")
    $assets.Add('worker-manifest.json')

    $full = @(foreach ($asset in $assets) { Join-Path $Release ($asset -replace '/', '\') })
    return @($full | Sort-Object -Unique)
}

# Every required asset must exist at its production path in the release, so a staging copy that
# silently lost a tree fails here and not at first run.
function Assert-WorkerBundleLayout {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] $Specs
    )

    foreach ($asset in @(Get-WorkerBundleRequiredAssets -Release $Release -Manifest $Manifest -Specs $Specs)) {
        if (-not (Test-Path -LiteralPath $asset)) {
            throw "staged release is missing worker asset: $asset"
        }
    }
}

# A shipped bundle must be bytecode-free: .pyc files are interpreter-version-specific machine
# state that no user's install can meaningfully validate, they are written beside a source by
# any accidental compile, and a stale one silently shadows the source it was built from. This is
# the staging-source scan: it runs on the bundle source before the copy, so a leak is named in
# seconds; the release-level machine-state rule owns the copied tree.
function Assert-WorkerBundleBytecodeFree {
    param([Parameter(Mandatory)] [string]$Root)

    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "worker bundle bytecode scan: the scan root does not exist: $Root"
    }
    $rootFull = (Get-Item -LiteralPath $Root).FullName.TrimEnd('\')
    # Two filtered traversals rather than one materialized pass: the bundle carries hundreds of
    # thousands of files, and only these two shapes matter.
    $offenders = @(
        foreach ($dir in @(Get-ChildItem -LiteralPath $rootFull -Recurse -Directory -Filter '__pycache__' `
                    -Force -ErrorAction SilentlyContinue)) { $dir.FullName }
        foreach ($file in @(Get-ChildItem -LiteralPath $rootFull -Recurse -File -Filter '*.pyc' `
                    -Force -ErrorAction SilentlyContinue)) { $file.FullName }
    )
    if ($offenders.Count -eq 0) { return }

    $relative = @($offenders | ForEach-Object { $_.Substring($rootFull.Length + 1) } | Sort-Object)
    $named = @($relative[0..([Math]::Min(2, $relative.Count - 1))])
    throw ("the staged bundle carries bytecode the release must not ship: {0} bytecode path(s) under {1}, first {2}." -f `
            $relative.Count, $rootFull, ($named -join ', '))
}

# Every manifest pin must hold at its EXACT production path in the staged release: right content
# at the right place. A hash that exists somewhere else in the tree satisfies nothing; a wrong
# file at the pinned name is a corrupt bundle.
function Assert-WorkerBundlePins {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest
    )

    $pins = @($Manifest.pins)
    if ($pins.Count -lt 1) { throw 'worker manifest pins no production assets.' }
    foreach ($pin in $pins) {
        $full = Join-Path $Release ($pin.path -replace '/', '\')
        if (-not (Test-Path -LiteralPath $full)) {
            throw "pinned asset missing at its exact production path: $($pin.path) ($($pin.what))."
        }
        $length = (Get-Item -LiteralPath $full).Length
        if ($length -ne $pin.bytes) {
            throw "pinned asset $($pin.path) ($($pin.what)) is $length bytes, manifest pins $($pin.bytes)."
        }
        $actual = Get-BuildSha256 $full
        if ($actual -ne $pin.sha256) {
            throw "pinned asset $($pin.path) ($($pin.what)) has sha256 $actual, manifest pins $($pin.sha256); the staged bundle is corrupt."
        }
    }
}

# Per-runtime deep verification: one walk of the vendored packages root, where every
# distribution's files must match its dist-info RECORD, and the runtime ._pth must never
# re-enable ambient site resolution. The packages map, the RECORD skips, the ._pth location and
# the patch targets all come from the spec record.
function Assert-WorkerBundlePackages {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] $Specs
    )

    foreach ($spec in @($Specs)) {
        $packages = Join-Path $Release ("runtime/$($spec.Name)/packages" -replace '/', '\')
        $map = $Manifest.($spec.Manifest.PackagesKey)
        if ($null -eq $map) {
            throw "worker manifest has no '$($spec.Manifest.PackagesKey)' package map for the $($spec.Name) runtime."
        }
        $skip = @($spec.Manifest.Labels.RecordSkip)
        foreach ($property in $map.PSObject.Properties) {
            $distInfoName = Split-Path -Leaf $property.Value.path
            if ($skip -contains $distInfoName) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $packages $distInfoName))) {
                throw "pinned package $($property.Value.distribution) $($property.Value.version) is not vendored at $($property.Value.path)."
            }
        }
        Test-PackageRecordTree -PackagesRoot $packages -PatchedRelative @($spec.Patch.Targets)

        $pthPath = $Manifest.($spec.Manifest.SectionName).pthPath
        $pth = Get-Content -LiteralPath (Join-Path $Release ($pthPath -replace '/', '\')) -Raw
        if ($pth -match 'import\s+site') {
            throw ('the shipped ' + $spec.Name + ' runtime ._pth re-enables ambient site resolution ("import site"); the bundle would import machine state.')
        }
    }
}

# Proves the staged runtime resolves every non-OS native dependency app-locally: the loader is
# restricted to the application directory plus explicit add_dll_directory entries (system32 is
# out of the search path), then the real production import stack must still load. The runtime
# under proof is the single spec that declares SelfContainmentProof.
function Assert-WorkerBundleSelfContained {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] $Specs,
        [Parameter(Mandatory)] [string]$BundleRoot,
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$TempDir,
        [Parameter(Mandatory)] [string]$EvidencePath,
        [Parameter(Mandatory)] [string]$WorkingDirectory
    )

    $proven = @(@($Specs) | Where-Object { $_.SelfContainmentProof -eq $true })
    if ($proven.Count -ne 1) {
        throw "expected exactly one worker runtime spec with SelfContainmentProof = `$true, found $($proven.Count)."
    }
    $spec = $proven[0]

    $proofSource = @'
import ctypes, json, os, sys
LOAD_LIBRARY_SEARCH_APPLICATION_DIR = 0x200
LOAD_LIBRARY_SEARCH_USER_DIRS = 0x400
if not ctypes.windll.kernel32.SetDefaultDllDirectories(
        LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS):
    raise SystemExit("SetDefaultDllDirectories failed")
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "isolated": bool(sys.flags.isolated),
    "site_imported": "site" in sys.modules,
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
}
# Hash-verified pins do not prove a loadable model: preshed 3.0.14 shipped a binary that
# rejects spaCy's tokenizer keys, so every spacy.load failed while every pin matched.
model_path = sys.argv[1] if len(sys.argv) > 1 else ""
if model_path:
    if not os.path.isdir(model_path):
        raise SystemExit("staged spaCy pipeline missing: " + model_path)
    nlp = spacy.load(model_path)
    probe = nlp.tokenizer("Don't go -- it's 3.5%!")
    info["spacy_model"] = {
        "components": list(nlp.pipe_names),
        "tokenizer_rules": len(nlp.tokenizer.rules),
        "probe_tokens": [token.text for token in probe],
    }
print(json.dumps(info))
'@
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $proofFile = Join-Path $TempDir 'self-containment-proof.py'
    Set-Content -Path $proofFile -Value $proofSource -Encoding UTF8
    $stdoutFile = Join-Path $TempDir 'self-containment-proof.out'
    $stderrFile = Join-Path $TempDir 'self-containment-proof.err'
    $env:HF_HUB_OFFLINE = '1'
    $env:TRANSFORMERS_OFFLINE = '1'

    $python = Join-Path $Release ($Manifest.($spec.Manifest.SectionName).pythonExePath -replace '/', '\')
    $spacyModel = Join-Path $Release ($Manifest.spacyModel.path -replace '/', '\')
    Write-Host '==> self-containment-proof'
    # -B first: -I implies -E, so the harness's PYTHONDONTWRITEBYTECODE never reaches this
    # child, and a proof without -B litters the release with __pycache__ beside the vendored
    # packages. Keep the proof from mutating the tree it is proving.
    $result = Invoke-TreeProcess -FilePath $python -ArgumentList @('-B', '-I', $proofFile, $spacyModel) `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds 900 `
        -StdoutFile $stdoutFile -StderrFile $stderrFile
    $stderr = if (Test-Path -LiteralPath $stderrFile) { (Get-Content -LiteralPath $stderrFile -Raw) } else { '' }
    if ($result.ExitCode -ne 0) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "the published runtime self-containment proof failed with exit code $($result.ExitCode).$diagnostics`nCaptured output: $stdoutFile and $stderrFile"
    }
    $proofJson = if (Test-Path -LiteralPath $stdoutFile) { (Get-Content -LiteralPath $stdoutFile -Raw).Trim() } else { '' }
    if (-not $proofJson) {
        throw "the published runtime failed the non-OS native dependency check (system32 excluded from DLL search): $stderr"
    }
    $proofInfo = $proofJson | ConvertFrom-Json
    # A vendored package importing site explicitly would still land in sys.modules; user
    # site stays dead under -I (check_enableusersite refuses isolated mode), so the hard
    # contract here is the flag itself.
    if (-not $proofInfo.isolated) {
        throw 'the published runtime did not boot in isolated mode (-I); ambient machine state could reach the worker.'
    }
    Write-Host "runtime self-containment: $proofJson"

    $evidenceDir = Split-Path -Parent $EvidencePath
    if ($evidenceDir) { New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null }
    @{
        stagedAt = (Get-Date).ToString('o')
        manifest = $ManifestPath
        bundle   = $BundleRoot
        release  = $Release
        runtime  = $proofInfo
    } | ConvertTo-Json -Depth 4 | Set-Content -Path $EvidencePath -Encoding UTF8
}

# Stages the bundle into the release folder and returns the manifest as it shipped there. A
# missing bundle runtime is rebuilt first: the build reads the surviving cache root, so a
# cleared scratch root costs a rebuild, not a re-download.
function Publish-WorkerBundleStage {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$BundleRoot,
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$TempDir,
        [Parameter(Mandatory)] [string]$WorkRoot
    )

    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        throw "Worker bundle manifest is missing: $ManifestPath. Run build/Invoke-Build.ps1 -WorkerManifest to produce it."
    }
    $specs = @(Get-WorkerRuntimeSpecs)
    $bundleManifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    # python.exe is the runtime's existence proof; its path comes from the manifest section the
    # rail emits, so no runtime is named here.
    $runtimeFiles = @(foreach ($spec in $specs) {
            Join-Path $BundleRoot ($bundleManifest.($spec.Manifest.SectionName).pythonExePath -replace '/', '\')
        })
    $missing = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
    if ($missing.Count -gt 0) {
        New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
        $bundleOut = Join-Path $TempDir 'worker-bundle.out'
        $bundleErr = Join-Path $TempDir 'worker-bundle.err'
        Write-Host "==> worker-bundle (missing runtime at $($missing[0]))"
        $bundleBuild = Invoke-TreeProcess -FilePath (Get-PowerShellHostPath) -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
            '-File', (Join-Path $Repo 'build/Invoke-Build.ps1'), '-WorkerManifest') `
            -WorkingDirectory $Repo -DeadlineSeconds 3600 `
            -StdoutFile $bundleOut -StderrFile $bundleErr
        if ($bundleBuild.ExitCode -ne 0) {
            throw "Worker bundle rebuild failed with exit code $($bundleBuild.ExitCode). Captured output: $bundleOut and $bundleErr"
        }
        $missing = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
        if ($missing.Count -gt 0) {
            throw "Worker bundle runtime is missing at $($missing[0]) even after a rebuild. Run: pwsh -NoProfile -ExecutionPolicy Bypass -File build/Invoke-Build.ps1 -WorkerManifest"
        }
    }

    # The staging scan names a leak in the source before staging, so it costs seconds instead of
    # the full tree walk. The release-level machine-state rule (Assert-BundlePurity, in the manifest
    # verification that runs later in the same Publish) owns what the staging pass and the
    # worker-source step introduce, including __pycache__ and *.pyc.
    Assert-WorkerBundleBytecodeFree -Root $BundleRoot

    # ADR-0009: link the immutable runtime and model assets so the build holds the bytes once.
    # Delete both trees first, so a link is never written through a file an earlier staged copy
    # shares. The spaCy tree ships as a copy: only the download cache supplies immutable files.
    foreach ($tree in @('runtime', 'models')) {
        $staged = Join-Path $Release $tree
        if (Test-Path -LiteralPath $staged) {
            Remove-Item -LiteralPath $staged -Recurse -Force
        }
    }
    New-BuildHardLinkTree -Source (Join-Path $BundleRoot 'runtime') `
        -Destination (Join-Path $Release 'runtime')
    $releaseModels = Join-Path $Release 'models'
    New-Item -ItemType Directory -Force -Path $releaseModels | Out-Null
    foreach ($model in $bundleManifest.models.PSObject.Properties) {
        New-BuildHardLink -Source (Join-Path $Downloads $model.Name) `
            -Destination (Join-Path $Release ($model.Value.path -replace '/', '\'))
    }
    # The bundle generates each Hugging Face repository's refs/main, and only the snapshot files
    # come from the downloads cache. Ship the ref as a copy or offline resolution cannot pick a
    # commit.
    $bundleHuggingFace = Join-Path $BundleRoot 'models/huggingface'
    foreach ($ref in @(Get-ChildItem -LiteralPath $bundleHuggingFace -Recurse -File -Force |
                Where-Object { $_.Directory.Name -eq 'refs' })) {
        $destination = Join-Path $Release ([System.IO.Path]::GetRelativePath($BundleRoot, $ref.FullName))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath $ref.FullName -Destination $destination -Force
    }
    Copy-Item -LiteralPath (Join-Path $BundleRoot 'models/spacy') `
        -Destination (Join-Path $releaseModels 'spacy') -Recurse -Force
    Invoke-BuildRobocopy -Name 'stage-worker-source' -ArgumentList @(
        (Join-Path $Repo 'workers'), (Join-Path $Release 'workers'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 900 -WorkingDirectory $Repo
    # The single protocol source is vendored into each shipped worker tree under the name the
    # worker imports, exactly as the bundle step does; the shared original ships too.
    foreach ($spec in $specs) {
        Copy-Item -LiteralPath (Join-Path $Repo $spec.SharedProtocol) `
            -Destination (Join-Path $Release (Join-Path $spec.WorkerSource 'protocol.py')) -Force
    }
    # The manifest is part of the shipped app: the runtime verification reads it from the
    # application folder.
    Copy-Item -LiteralPath $ManifestPath -Destination (Join-Path $Release 'worker-manifest.json') -Force

    $manifest = Get-Content -LiteralPath (Join-Path $Release 'worker-manifest.json') -Raw | ConvertFrom-Json
    Assert-WorkerBundleLayout -Release $Release -Manifest $manifest -Specs $specs
    Write-Host "worker bundle staged: $Release"
    return $manifest
}
