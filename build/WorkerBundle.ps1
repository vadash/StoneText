<#
.SYNOPSIS
    Stages the pinned worker bundle into the release folder and verifies it there.

.DESCRIPTION
    One module owns both halves of the bundle contract: the staging copy (runtime, models,
    worker source, vendored protocol, manifest) and the exact-path verification of what
    landed. build/Invoke-Checks.ps1 publishes the application and then calls these functions,
    so a bundle defect is named by one implementation.

    Verification never trusts the build output a second time: every manifest pin must hold at
    its exact production path in the staged release, every vendored package must match its
    dist-info RECORD, and the shipped interpreter must boot isolated and resolve its whole
    production import stack with the DLL search restricted to the application directory.

    Every per-runtime difference (packages map, ._pth location, patch targets, RECORD skips)
    comes from the spec records in build/WorkerRuntimes.ps1. This module selects the runtime
    to prove by data, never by name.

    Invoke-WorkerBundleSelfTest proves these rules against a synthetic staged release: a clean
    release passes, and a corrupted pin, a deleted asset, a site-enabling ._pth, a vendored file
    that drifted from its RECORD and planted bytecode are each refused by name.
#>

. (Join-Path $PSScriptRoot 'WorkerRuntimes.ps1')

# Deep-verifies one vendored package against its RECORD: every listed file must be present at
# its recorded size and urlsafe-base64 SHA-256. Patched files are excluded here; they are pinned
# individually with their after-patch hashes.
function Test-PackageRecord {
    param([string]$PackagesRoot, [string]$DistInfoName, [string[]]$PatchedRelative)
    $recordPath = Join-Path (Join-Path $PackagesRoot $DistInfoName) 'RECORD'
    foreach ($line in @(Get-Content $recordPath)) {
        if (-not $line.Trim()) { continue }
        $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
        $relative = $fields[0].relativePath
        $hashField = $fields[0].hash
        $sizeField = $fields[0].size
        if (-not $hashField) { continue }
        if ($PatchedRelative -contains $relative) { continue }
        # RECORD entries are relative to the installation root (the packages directory). For
        # Windows --target console scripts pip records a venv-style relative path
        # ("../../bin/normalizer.exe": two levels up to the prefix, then bin); with --target
        # the prefix IS the root, so the leading parent segments denote the root itself.
        # Strip exactly those segments; any remaining parent segment escapes and is refused.
        $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
        $stripped = $relative -replace '^(?:[.][.][/\\])+', ''
        if (($stripped -split '[\\/]') -contains '..') {
            throw "vendored package $DistInfoName RECORD entry $relative escapes the vendored packages root."
        }
        $target = [System.IO.Path]::GetFullPath((Join-Path $rootFull $stripped))
        if (-not (Test-Path $target)) {
            throw "vendored package $DistInfoName is missing a recorded file: $relative."
        }
        if ($sizeField -and (Get-Item $target).Length -ne [int64]$sizeField) {
            throw "vendored package $DistInfoName file $relative has size $((Get-Item $target).Length), RECORD records $sizeField."
        }
        if (-not $hashField.StartsWith('sha256=')) {
            throw "vendored package $DistInfoName file $relative carries an unsupported RECORD hash: $hashField."
        }
        $base64 = $hashField.Substring(7).Replace('-', '+').Replace('_', '/')
        switch ($base64.Length % 4) {
            2 { $base64 += '==' }
            3 { $base64 += '=' }
        }
        $expected = [System.BitConverter]::ToString([System.Convert]::FromBase64String($base64)).Replace('-', '').ToLowerInvariant()
        $actual = Get-BuildSha256 $target
        if ($actual -ne $expected) {
            throw "vendored package $DistInfoName file $relative has sha256 $actual, RECORD records $expected; the shipped package tree is corrupt."
        }
    }
}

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
# any accidental compile, and a stale one silently shadows the source it was built from. Naming
# the leak at its source keeps a 3 GB staging copy from happening first.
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

# Per-runtime deep verification: each vendored package's files must match its dist-info RECORD,
# and the runtime ._pth must never re-enable ambient site resolution. The packages map, the
# RECORD skips, the ._pth location and the patch targets all come from the spec record.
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
        $patchedRelative = @($spec.Patch.Targets)
        foreach ($property in $map.PSObject.Properties) {
            $distInfoName = Split-Path -Leaf $property.Value.path
            if ($skip -contains $distInfoName) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $packages $distInfoName))) {
                throw "pinned package $($property.Value.distribution) $($property.Value.version) is not vendored at $($property.Value.path)."
            }
            Test-PackageRecord -PackagesRoot $packages -DistInfoName $distInfoName -PatchedRelative $patchedRelative
        }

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
        [Parameter(Mandatory)] [string]$TempDir,
        [Parameter(Mandatory)] [string]$WorkRoot
    )

    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        throw "Worker bundle manifest is missing: $ManifestPath. Run build/Invoke-WorkerBundle.ps1 to produce it."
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
        $bundleBuild = Invoke-TreeProcess -FilePath 'powershell.exe' -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
            '-File', (Join-Path $Repo 'build/Invoke-WorkerBundle.ps1')) `
            -WorkingDirectory $Repo -DeadlineSeconds 3600 `
            -StdoutFile $bundleOut -StderrFile $bundleErr
        if ($bundleBuild.ExitCode -ne 0) {
            throw "Worker bundle rebuild failed with exit code $($bundleBuild.ExitCode). Captured output: $bundleOut and $bundleErr"
        }
        $missing = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
        if ($missing.Count -gt 0) {
            throw "Worker bundle runtime is missing at $($missing[0]) even after a rebuild. Run: powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/Invoke-WorkerBundle.ps1"
        }
    }

    # Scan the source before the copy: a leak named here costs seconds, the same leak named
    # after staging costs the full 3 GB copy. The release scan after it proves the copy and the
    # worker-source step did not introduce what the source did not have.
    Assert-WorkerBundleBytecodeFree -Root $BundleRoot

    Invoke-BuildRobocopy -Name 'stage-worker-bundle' -ArgumentList @(
        (Join-Path $BundleRoot 'runtime'), (Join-Path $Release 'runtime'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800 -WorkingDirectory $WorkRoot
    Invoke-BuildRobocopy -Name 'stage-worker-models' -ArgumentList @(
        (Join-Path $BundleRoot 'models'), (Join-Path $Release 'models'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800 -WorkingDirectory $WorkRoot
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
    Assert-WorkerBundleBytecodeFree -Root $Release
    Assert-WorkerBundleLayout -Release $Release -Manifest $manifest -Specs $specs
    Write-Host "worker bundle staged: $Release"
    return $manifest
}

# Synthetic proof of the staging rules: no network, no python, seconds. The fixture is built
# from the real spec records, so the rules under test are the shipped ones.
function Invoke-WorkerBundleSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'worker-bundle-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    $release = Join-Path $root 'release'
    $specs = @(Get-WorkerRuntimeSpecs)

    function Add-FixtureFile {
        param([string]$Path, [string]$Content = 'fixture')
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent ($Path -replace '/', '\')) | Out-Null
        Set-Content -LiteralPath $Path -Value $Content -NoNewline -Encoding ASCII
    }
    # A guard is proven by a refusal that names the asset and the reason, never by acceptance.
    function Assert-Refused {
        param([string]$Label, [scriptblock]$Action, [string[]]$Needles)
        $message = try { & $Action | Out-Null; '' } catch { [string]$_.Exception.Message }
        if (-not $message) { throw "worker bundle self-test: $Label was accepted." }
        $missing = @($Needles | Where-Object { -not $message.Contains($_) })
        if ($missing) { throw "worker bundle self-test: $Label failed without '$($missing[0])': $message" }
    }
    # pip records urlsafe-base64 without padding; this form keeps acceptance on the real decode path.
    function Get-RecordHash {
        param([string]$Path)
        $hash = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.IO.File]::ReadAllBytes($Path))
        return 'sha256=' + [Convert]::ToBase64String($hash).Replace('+', '-').Replace('/', '_').TrimEnd('=')
    }

    # The smallest staged release the four checks accept, derived from the spec records.
    $model = "models/$($specs[0].Name)/fixture.bin"
    $spacy = "models/spacy/$($specs[0].Name)-fixture-model"
    foreach ($path in @($model, "$spacy/config.cfg")) { Add-FixtureFile "$release/$path" | Out-Null }
    $manifest = [ordered]@{
        models     = [ordered]@{ 'fixture-model.bin' = [ordered]@{ path = $model } }
        spacyModel = [ordered]@{ name = 'fixture'; path = $spacy }
    }
    $pinned = @($model, "$spacy/config.cfg")
    foreach ($spec in $specs) {
        $prefix = "runtime/$($spec.Name)"
        $module = "$prefix/packages/$($spec.Name)_fixture/module.py"
        $runtime = @("$prefix/python.exe", "$prefix/python312._pth", "$($spec.WorkerSource)/worker.py")
        foreach ($asset in $runtime + @("$($spec.WorkerSource)/protocol.py", [string]$spec.SharedProtocol, $module)) {
            Add-FixtureFile "$release/$asset" | Out-Null
        }
        $pinned += $runtime
        $distInfo = "$($spec.Name)_fixture-1.0.dist-info"
        $record = "$($spec.Name)_fixture/module.py,$(Get-RecordHash "$release/$module"),$((Get-Item "$release/$module").Length)"
        Add-FixtureFile "$release/$prefix/packages/$distInfo/RECORD" ($record, "$distInfo/RECORD,," -join "`n") | Out-Null
        $manifest[$spec.Manifest.PackagesKey] = [ordered]@{ $distInfo = [ordered]@{ distribution = "$($spec.Name)-fixture"; version = '1.0'; path = "$prefix/packages/$distInfo" } }
        $manifest[$spec.Manifest.SectionName] = [ordered]@{ pythonExePath = "$prefix/python.exe"; pthPath = "$prefix/python312._pth" }
    }
    $manifest.pins = @(foreach ($path in $pinned) {
            [ordered]@{ path = $path; bytes = (Get-Item "$release/$path").Length; sha256 = Get-BuildSha256 "$release/$path"; what = 'fixture pin' } 
        })
    $json = $manifest | ConvertTo-Json -Depth 6
    Set-Content -LiteralPath "$release/worker-manifest.json" -Value $json -Encoding UTF8
    $staged = $json | ConvertFrom-Json

    function Assert-CleanBundle {
        Assert-WorkerBundleBytecodeFree -Root $release
        Assert-WorkerBundleLayout -Release $release -Manifest $staged -Specs $specs
        Assert-WorkerBundlePins -Release $release -Manifest $staged
        Assert-WorkerBundlePackages -Release $release -Manifest $staged -Specs $specs
    }
    Assert-CleanBundle

    # A flipped byte must name the path, the manifest sha256 and the recomputed sha256.
    $pin = "$release/$model"
    $recorded = @($staged.pins | Where-Object { $_.path -eq $model })[0].sha256
    $intact = Get-Content -LiteralPath $pin -Raw
    Set-Content -LiteralPath $pin -Value ('Z' + $intact.Substring(1)) -NoNewline -Encoding ASCII
    Assert-Refused 'a corrupted pinned file' `
    { Assert-WorkerBundlePins -Release $release -Manifest $staged } @($model, $recorded, (Get-BuildSha256 $pin))
    Set-Content -LiteralPath $pin -Value $intact -NoNewline -Encoding ASCII

    # A staged copy that lost a required tree must fail here, not at first run.
    $worker = "$($specs[0].WorkerSource)/worker.py"
    $intact = Get-Content -LiteralPath "$release/$worker" -Raw
    Remove-Item -LiteralPath "$release/$worker" -Force
    Assert-Refused 'a deleted required asset' -Needles @($worker -replace '/', '\') `
        -Action { Assert-WorkerBundleLayout -Release $release -Manifest $staged -Specs $specs }
    Add-FixtureFile "$release/$worker" $intact | Out-Null

    # An ._pth that re-enables ambient site resolution would ship machine state.
    $pth = "$release/runtime/$($specs[-1].Name)/python312._pth"
    $intact = Get-Content -LiteralPath $pth -Raw
    Set-Content -LiteralPath $pth -Value ($intact + "`nimport site") -NoNewline -Encoding ASCII
    Assert-Refused 'a ._pth that re-enables site' -Needles @($specs[-1].Name, 're-enables ambient site resolution') `
        -Action { Assert-WorkerBundlePackages -Release $release -Manifest $staged -Specs $specs }
    Set-Content -LiteralPath $pth -Value $intact -NoNewline -Encoding ASCII

    # A vendored file whose bytes drifted from its RECORD must fail on the recorded hash.
    $recordedFile = "$release/runtime/$($specs[0].Name)/packages/$($specs[0].Name)_fixture/module.py"
    $intact = Get-Content -LiteralPath $recordedFile -Raw
    Set-Content -LiteralPath $recordedFile -Value ('Z' + $intact.Substring(1)) -NoNewline -Encoding ASCII
    Assert-Refused 'a vendored file that drifted from its RECORD' -Needles @('RECORD records', 'fixture/module.py') `
        -Action { Assert-WorkerBundlePackages -Release $release -Manifest $staged -Specs $specs }
    Set-Content -LiteralPath $recordedFile -Value $intact -NoNewline -Encoding ASCII

    # An accidental compile writes __pycache__ beside a shipped worker; the scan names the directory
    # and the .pyc, so this arm covers both traversals.
    $bytecode = "$($specs[0].WorkerSource)\__pycache__\worker.cpython-312.pyc" -replace '/', '\'
    Add-FixtureFile "$release/$bytecode" 'bytecode' | Out-Null
    Assert-Refused 'planted bytecode in the staged worker tree' `
        -Needles @('bytecode the release must not ship', $bytecode, (Split-Path -Parent $bytecode), '2 bytecode path(s)') `
        -Action { Assert-WorkerBundleBytecodeFree -Root $release }
    Remove-Item -LiteralPath "$release/$(Split-Path -Parent $bytecode)" -Recurse -Force

    # Every corruption was restored in place, so the same release must pass again.
    Assert-CleanBundle
    Write-Host ('worker bundle self-test passed: 5 refusals by name (corrupted pin, deleted asset, ' +
        'site ._pth, drifted RECORD, planted bytecode) and a clean pass after every restore.')
}
