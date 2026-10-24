<#
.SYNOPSIS
    Contained build/check/publish runner for StoneText.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, temp, and home variable
    into the repository's two work roots BEFORE any tool runs: .work/cache survives scratch
    clears and .work/scratch holds this run's output. Every child starts through
    build/ProcessRunner.ps1 with a finite positive wall-clock deadline and kill-on-close job
    ownership: expiry terminates the whole process tree and is a named failure — never a
    success, a report, or a partial result. Run this script from a background or hidden CLI so
    nothing ever steals focus from the user's active window.

    Modes:
      Verify  - restore, build, format verification, fast test tier (Tier!=Slow);
              - pass -Slow to also run the slow tier (Tier=Slow) after the fast tier
      Publish - self-contained win-x64 folder publish into .work/scratch/release/StoneText-win-x64,
                then staging and exact-path verification of the pinned worker bundle. A missing
                worker bundle is rebuilt from the cached artifacts first.

    Clear this run's scratch output with build/Clear-WorkRoot.ps1. That command keeps
    .work/cache; pass -IncludeCache -Force to clear the cache too, which re-downloads
    everything on the next run.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify
#>
[CmdletBinding()]
param(
    [ValidateSet('Verify', 'Publish')]
    [string]$Mode = 'Verify',
    [switch]$Slow
)

$ErrorActionPreference = 'Stop'

# The harness sets every tool environment variable before the first child runs, and loads the
# one bounded process runner.
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'smoke/ScenarioRegistry.ps1')
. (Join-Path $PSScriptRoot 'WorkerRuntimeRail.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'checks'
$repo = $paths.Repo
$work = $paths.Work
$checks = $paths.ScratchChecks
$temp = $paths.Temp

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$solution = Join-Path $repo 'StoneText.slnx'

function Invoke-Step {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "==> $Name"
    & $Action
}

# Runs one bounded child and fails the step on a nonzero exit. Deadline expiry throws the
# runner's named deadline failure, which fails the step before any success path can run.
# Stream capture is never optional here: a failing child must leave its real stdout/stderr on
# disk under .work/scratch/checks and echoed into the failure message, or the console lies by
# silence.
function Invoke-ToolStep {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$ArgumentList,
        [int]$DeadlineSeconds,
        [string]$WorkingDirectory,
        [string]$StdoutFile,
        [string]$StderrFile
    )
    if (-not $StdoutFile) { $StdoutFile = Join-Path $checks "$Name.out" }
    if (-not $StderrFile) { $StderrFile = Join-Path $checks "$Name.err" }
    Write-Host "==> $Name"
    $result = Invoke-TreeProcess -FilePath $FilePath -ArgumentList $ArgumentList `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile:$StdoutFile -StderrFile:$StderrFile
    if ($result.ExitCode -ne 0) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "Step '$Name' failed with exit code $($result.ExitCode).$diagnostics`nCaptured output: $StdoutFile and $StderrFile"
    }
    return $result
}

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

Invoke-ToolStep -Name 'dotnet-version' -FilePath 'dotnet' -ArgumentList '--version' -DeadlineSeconds 120 -StdoutFile (Join-Path $temp 'dotnet-version.out') | Out-Null
$sdkActual = (Get-Content (Join-Path $temp 'dotnet-version.out') -Raw).Trim()
Write-Host "dotnet SDK: $sdkActual (pinned $($manifest.sdkVersion))"

if ($Mode -ne 'Publish') {
    # Permanent deadline proof: a fixture child/grandchild must die with the runner's deadline.
    Invoke-Step 'process-tree-runner-selftest' { Invoke-TreeRunnerSelfTest }
    Invoke-Step 'evidence-recorder-selftest' { Invoke-EvidenceRecorderSelfTest -TempDir $paths.Temp }
    Invoke-Step 'uia-driver-selftest' { Invoke-UiaDriverSelfTest }
    Invoke-Step 'verdict-suite' { Invoke-VerdictSuite -SamplesDir (Join-Path $PSScriptRoot 'smoke/samples') }
    Invoke-Step 'verdicts-selftest' { Invoke-VerdictsSelfTest -SamplesDir (Join-Path $PSScriptRoot 'smoke/samples') }
    Invoke-Step 'scenario-registry-selftest' { Invoke-SmokeScenarioRegistrySelfTest }
    Invoke-Step 'worker-runtime-rail-selftest' { Invoke-WorkerRuntimeRailSelfTest }
}

if ($Mode -eq 'Publish') {
    if ($sdkActual -ne $manifest.sdkVersion) {
        throw "Pinned SDK $($manifest.sdkVersion) is required for Publish; found $sdkActual."
    }
    $release = Join-Path $repo $manifest.output
    Invoke-ToolStep -Name 'publish' -FilePath 'dotnet' -ArgumentList @(
        'publish', (Join-Path $repo 'src/StoneText.App'),
        '-c', $manifest.configuration,
        '-r', $manifest.runtimeIdentifier,
        '--self-contained', 'true',
        "-p:RuntimeFrameworkVersion=$($manifest.runtimeVersion)",
        '-o', $release) -DeadlineSeconds 1800 -WorkingDirectory $repo
    $exe = Join-Path $release 'StoneText.exe'
    if (-not (Test-Path $exe)) {
        throw "Publish did not produce $exe."
    }

    # --- Worker bundle: the published app must carry its complete offline Python runtime. ---
    $bundle = $paths.ScratchWorkerBundle
    $bundleRuntime = Join-Path $bundle 'runtime/booknlp'
    $manifestPath = Join-Path $PSScriptRoot 'worker-manifest.json'
    if (-not (Test-Path (Join-Path $bundleRuntime 'python.exe'))) {
        # The bundle builds from the surviving cache root, so a cleared scratch root costs a
        # rebuild, not a re-download.
        $bundleOut = Join-Path $temp 'worker-bundle.out'
        $bundleErr = Join-Path $temp 'worker-bundle.err'
        Write-Host "==> worker-bundle (missing runtime at $bundleRuntime)"
        $bundleBuild = Invoke-TreeProcess -FilePath 'powershell.exe' -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
            '-File', (Join-Path $PSScriptRoot 'Invoke-WorkerBundle.ps1')) `
            -WorkingDirectory $repo -DeadlineSeconds 3600 `
            -StdoutFile $bundleOut -StderrFile $bundleErr
        if ($bundleBuild.ExitCode -ne 0) {
            throw "Worker bundle rebuild failed with exit code $($bundleBuild.ExitCode). Captured output: $bundleOut and $bundleErr"
        }
    }
    if (-not (Test-Path (Join-Path $bundleRuntime 'python.exe'))) {
        throw "Worker bundle runtime is missing at $bundleRuntime even after a rebuild. Run: powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/Invoke-WorkerBundle.ps1"
    }
    if (-not (Test-Path $manifestPath)) {
        throw "Worker bundle manifest is missing: $manifestPath. Run build/Invoke-WorkerBundle.ps1 to produce it."
    }
    $workerManifest = Get-Content $manifestPath -Raw | ConvertFrom-Json

    Invoke-BuildRobocopy -Name 'stage-worker-bundle' -ArgumentList @(
        (Join-Path $bundle 'runtime'), (Join-Path $release 'runtime'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800 -WorkingDirectory $work
    Invoke-BuildRobocopy -Name 'stage-worker-models' -ArgumentList @(
        (Join-Path $bundle 'models'), (Join-Path $release 'models'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800 -WorkingDirectory $work
    Invoke-BuildRobocopy -Name 'stage-worker-source' -ArgumentList @(
        (Join-Path $repo 'workers'), (Join-Path $release 'workers'),
        '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 900 -WorkingDirectory $repo
    # The single protocol source is vendored into each shipped worker tree under the name the
    # worker imports, exactly as the bundle step does; the shared original ships too.
    foreach ($tree in @('booknlp', 'edge')) {
        Copy-Item (Join-Path $repo 'workers/shared/protocol.py') (Join-Path $release "workers/$tree/protocol.py")
    }
    # The manifest is part of the shipped app: the runtime verification reads it from the
    # application folder.
    Copy-Item $manifestPath (Join-Path $release 'worker-manifest.json')
    foreach ($required in @(
            (Join-Path $release 'runtime/booknlp/python.exe'),
            (Join-Path $release 'workers/booknlp/worker.py'),
            (Join-Path $release 'workers/booknlp/protocol.py'),
            (Join-Path $release 'workers/shared/protocol.py'),
            (Join-Path $release 'runtime/edge/python.exe'),
            (Join-Path $release 'workers/edge/worker.py'),
            (Join-Path $release 'workers/edge/protocol.py'),
            (Join-Path $release 'models/booknlp/big/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'),
            (Join-Path $release 'models/booknlp/big/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'),
            (Join-Path $release 'models/booknlp/big/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'),
            (Join-Path $release 'models/spacy/en_core_web_sm/config.cfg'),
            (Join-Path $release 'worker-manifest.json'))) {
        if (-not (Test-Path $required)) { throw "staged release is missing worker asset: $required" }
    }

    Invoke-Step 'verify-worker-bundle' {
        # Every manifest pin must hold at its EXACT production path in the staged release: right
        # content at the right place. A hash that exists somewhere else in the tree satisfies
        # nothing; a wrong file at the pinned name is a corrupt bundle.
        $pins = @($workerManifest.pins)
        if ($pins.Count -lt 1) { throw 'worker manifest pins no production assets.' }
        foreach ($pin in $pins) {
            $full = Join-Path $release ($pin.path -replace '/', '\')
            if (-not (Test-Path $full)) {
                throw "pinned asset missing at its exact production path: $($pin.path) ($($pin.what))."
            }
            $length = (Get-Item $full).Length
            if ($length -ne $pin.bytes) {
                throw "pinned asset $($pin.path) ($($pin.what)) is $length bytes, manifest pins $($pin.bytes)."
            }
            $actual = Get-BuildSha256 $full
            if ($actual -ne $pin.sha256) {
                throw "pinned asset $($pin.path) ($($pin.what)) has sha256 $actual, manifest pins $($pin.sha256); the staged bundle is corrupt."
            }
        }
        # Deep verification: each vendored package's files must match its dist-info RECORD, and
        # the runtime ._pth must never re-enable ambient site resolution.
        $packages = Join-Path $release 'runtime/booknlp/packages'
        $patchedRelative = @('booknlp/english/entity_tagger.py', 'booknlp/english/bert_qa.py', 'booknlp/english/litbank_coref.py')
        foreach ($property in $workerManifest.packages.PSObject.Properties) {
            $distInfoName = Split-Path -Leaf $property.Value.path
            if (-not (Test-Path (Join-Path $packages $distInfoName))) {
                throw "pinned package $($property.Value.distribution) $($property.Value.version) is not vendored at $($property.Value.path)."
            }
            Test-PackageRecord -PackagesRoot $packages -DistInfoName $distInfoName -PatchedRelative $patchedRelative
        }
        $pth = Get-Content (Join-Path $release 'runtime/booknlp/python312._pth') -Raw
        if ($pth -match 'import\s+site') {
            throw 'the shipped runtime ._pth re-enables ambient site resolution ("import site"); the bundle would import machine state.'
        }
        # Edge deep verification: the same exact-path RECORD discipline for the vendored
        # edge-tts runtime, with the edge patch targets excluded from the RECORD check because
        # they are pinned individually with their after-patch hashes.
        $edgePackages = Join-Path $release 'runtime/edge/packages'
        $edgePatchedRelative = @('edge_tts/communicate.py', 'edge_tts/constants.py')
        foreach ($property in $workerManifest.edgePackages.PSObject.Properties) {
            $distInfoName = Split-Path -Leaf $property.Value.path
            if (-not (Test-Path (Join-Path $edgePackages $distInfoName))) {
                throw "pinned edge package $($property.Value.distribution) $($property.Value.version) is not vendored at $($property.Value.path)."
            }
            Test-PackageRecord -PackagesRoot $edgePackages -DistInfoName $distInfoName -PatchedRelative $edgePatchedRelative
        }
        $edgePth = Get-Content (Join-Path $release 'runtime/edge/python312._pth') -Raw
        if ($edgePth -match 'import\s+site') {
            throw 'the shipped edge runtime ._pth re-enables ambient site resolution ("import site"); the bundle would import machine state.'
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
    "isolated": bool(sys.flags.isolated),
    "site_imported": "site" in sys.modules,
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
}
print(json.dumps(info))
'@
        $proofFile = Join-Path $temp 'self-containment-proof.py'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $proofFile) | Out-Null
        Set-Content -Path $proofFile -Value $proofSource -Encoding UTF8
        $env:HF_HUB_OFFLINE = '1'
        $env:TRANSFORMERS_OFFLINE = '1'
        $proof = Invoke-ToolStep -Name 'self-containment-proof' `
            -FilePath (Join-Path $release 'runtime/booknlp/python.exe') `
            -ArgumentList @('-I', $proofFile) `
            -DeadlineSeconds 900 -WorkingDirectory $repo `
            -StdoutFile (Join-Path $temp 'self-containment-proof.out') `
            -StderrFile (Join-Path $temp 'self-containment-proof.err')
        $proofJson = (Get-Content (Join-Path $temp 'self-containment-proof.out') -Raw).Trim()
        if (-not $proofJson) {
            throw "the published runtime failed the non-OS native dependency check (system32 excluded from DLL search): $((Get-Content (Join-Path $temp 'self-containment-proof.err') -Raw))"
        }
        $proofInfo = $proofJson | ConvertFrom-Json
        # A vendored package importing site explicitly would still land in sys.modules; user
        # site stays dead under -I (check_enableusersite refuses isolated mode), so the hard
        # contract here is the flag itself.
        if (-not $proofInfo.isolated) {
            throw 'the published runtime did not boot in isolated mode (-I); ambient machine state could reach the worker.'
        }
        Write-Host "runtime self-containment: $proofJson"
        @{
            stagedAt = (Get-Date).ToString('o')
            manifest = $manifestPath
            bundle = $bundle
            release = $release
            runtime = ($proofJson | ConvertFrom-Json)
        } | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $checks 'worker-bundle-staging.json') -Encoding UTF8
    }

    Write-Host "Publish complete: $release"
    exit 0
}

Invoke-ToolStep -Name 'restore' -FilePath 'dotnet' -ArgumentList @('restore', $solution) -DeadlineSeconds 1800 -WorkingDirectory $repo
Invoke-ToolStep -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug', '--no-restore') -DeadlineSeconds 1800 -WorkingDirectory $repo
Invoke-ToolStep -Name 'format' -FilePath 'dotnet' -ArgumentList @('format', $solution, '--verify-no-changes', '--no-restore') -DeadlineSeconds 1800 -WorkingDirectory $repo
Invoke-ToolStep -Name 'test' -FilePath 'dotnet' -ArgumentList @(
    'test', $solution, '-c', 'Debug', '--no-build', '--filter', 'Tier!=Slow',
    '--logger', 'trx;LogFileName=results.trx',
    '--results-directory', $checks) -DeadlineSeconds 3600 -WorkingDirectory $repo
if ($Slow) {
    Invoke-ToolStep -Name 'test-slow' -FilePath 'dotnet' -ArgumentList @(
        'test', $solution, '-c', 'Debug', '--no-build', '--filter', 'Tier=Slow',
        '--logger', 'trx;LogFileName=results-slow.trx',
        '--results-directory', $checks) -DeadlineSeconds 3600 -WorkingDirectory $repo
}
Write-Host "All checks passed. Results: $checks"
