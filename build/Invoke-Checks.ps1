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
                then staging and exact-path verification of the pinned worker bundle. Both stages
                live in build/WorkerBundle.ps1. A missing worker bundle is rebuilt from the cached
                artifacts first.

    Clear this run's scratch output with build/Clear-WorkScratch.ps1 (fast robocopy pass;
    build/Clear-WorkRoot.ps1 does the same). The cache root survives; build/Clear-WorkCache.ps1
    -Force clears it too, which re-downloads everything on the next run.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify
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
. (Join-Path $PSScriptRoot 'WorkerBundle.ps1')
. (Join-Path $PSScriptRoot 'FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'BundleManifest.ps1')
. (Join-Path $PSScriptRoot 'ContainmentProbe.ps1')
. (Join-Path $PSScriptRoot 'LineCount.ps1')
. (Join-Path $PSScriptRoot 'SourceSize.ps1')
. (Join-Path $PSScriptRoot 'Pssa.ps1')
. (Join-Path $PSScriptRoot 'Hook.ps1')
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

Invoke-ToolStep -Name 'dotnet-version' -FilePath 'dotnet' -ArgumentList '--version' -DeadlineSeconds 120 -StdoutFile (Join-Path $temp 'dotnet-version.out') | Out-Null
$sdkActual = (Get-Content (Join-Path $temp 'dotnet-version.out') -Raw).Trim()
Write-Host "dotnet SDK: $sdkActual (pinned $($manifest.sdkVersion))"

if ($Mode -ne 'Publish') {
    # Permanent deadline proof: a fixture child/grandchild must die with the runner's deadline.
    Invoke-Step 'process-tree-runner-selftest' { Invoke-TreeRunnerSelfTest }
    Invoke-Step 'build-clear-selftest' { Invoke-BuildClearSelfTest }
    Invoke-Step 'build-harness-selftest' { Invoke-BuildHarnessSelfTest -TempDir $paths.Temp }
    Invoke-Step 'build-parts-selftest' { Invoke-BuildPartsSelfTest -TempDir $paths.Temp }
    Invoke-Step 'evidence-recorder-selftest' { Invoke-EvidenceRecorderSelfTest -TempDir $paths.Temp }
    Invoke-Step 'uia-driver-selftest' { Invoke-UiaDriverSelfTest }
    Invoke-Step 'verdict-suite' { Invoke-VerdictSuite -SamplesDir (Join-Path $PSScriptRoot 'smoke/samples') }
    Invoke-Step 'verdicts-selftest' { Invoke-VerdictsSelfTest -SamplesDir (Join-Path $PSScriptRoot 'smoke/samples') }
    Invoke-Step 'scenario-registry-selftest' { Invoke-SmokeScenarioRegistrySelfTest }
    Invoke-Step 'worker-runtime-rail-selftest' { Invoke-WorkerRuntimeRailSelfTest -TempDir $paths.Temp }
    Invoke-Step 'worker-bundle-selftest' { Invoke-WorkerBundleSelfTest -TempDir $paths.Temp }
    Invoke-Step 'ffmpeg-bundle-selftest' { Invoke-FfmpegBundleSelfTest -TempDir $paths.Temp }
    Invoke-Step 'phonon-bundle-selftest' { Invoke-PhononBundleSelfTest -TempDir $paths.Temp }
    Invoke-Step 'bundle-manifest-selftest' { Invoke-BundleManifestSelfTest -TempDir $paths.Temp }
    Invoke-Step 'containment-probe-selftest' { Invoke-ContainmentProbeSelfTest -TempDir $paths.Temp }
    Invoke-Step 'line-count-selftest' { Invoke-LineCountSelfTest -TempDir $paths.Temp }
    Invoke-Step 'source-size-selftest' { Invoke-SourceSizeSelfTest -TempDir $paths.Temp }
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
    $manifestPath = Join-Path $PSScriptRoot 'worker-manifest.json'
    $workerSpecs = @(Get-WorkerRuntimeSpecs)
    $workerManifest = Invoke-Step 'stage-worker-bundle' {
        Publish-WorkerBundleStage -Repo $repo -Release $release -BundleRoot $bundle `
            -ManifestPath $manifestPath -TempDir $temp -WorkRoot $work
    }

    Invoke-Step 'verify-worker-bundle' {
        Assert-WorkerBundlePins -Release $release -Manifest $workerManifest
        Assert-WorkerBundlePackages -Release $release -Manifest $workerManifest -Specs $workerSpecs
    }

    Invoke-Step 'verify-self-contained-runtime' {
        Assert-WorkerBundleSelfContained -Release $release -Manifest $workerManifest -Specs $workerSpecs `
            -BundleRoot $bundle -ManifestPath $manifestPath -TempDir $temp `
            -EvidencePath (Join-Path $checks 'worker-bundle-staging.json') -WorkingDirectory $repo
    }

    $ffmpegManifest = Join-Path $PSScriptRoot 'ffmpeg-manifest.json'
    Invoke-Step 'stage-ffmpeg' {
        $record = Publish-FfmpegStage -ManifestPath $ffmpegManifest -Downloads $paths.CacheDownloads `
            -Vendor $paths.CacheVendor -Release $release -TempDir $temp
        $record | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $checks 'ffmpeg-staging.json') -Encoding UTF8
    }
    Invoke-Step 'verify-ffmpeg' {
        Assert-FfmpegStage -ManifestPath $ffmpegManifest -Release $release | Out-Null
    }

    # --- Phonon bundle: the pinned speech runtime, staged and re-verified without network. ---
    $phononManifest = Join-Path $PSScriptRoot 'phonon-manifest.json'
    Invoke-Step 'stage-phonon' {
        $record = Publish-PhononStage -ManifestPath $phononManifest -Downloads $paths.CacheDownloads `
            -Vendor $paths.CacheVendor -Release $release -TempDir $temp
        $record | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $checks 'phonon-staging.json') -Encoding UTF8
    }
    Invoke-Step 'verify-phonon' {
        Assert-PhononStage -ManifestPath $phononManifest -Release $release | Out-Null
    }

    # --- Bundle manifest: record what the assembled release contains, then re-verify it. ---
    # Every hash is computed from the release's own files, so staging drift is recorded as
    # drift rather than laundered through the worker pins. The manifest cannot record itself,
    # so it is excluded from the bundle totals on both sides.
    $bundleManifestPath = Join-Path $release 'bundle-manifest.json'
    $bundlePublishPin = Join-Path $PSScriptRoot 'publish.json'
    Invoke-Step 'write-bundle-manifest' {
        $record = Write-BundleManifest -Release $release -PublishManifestPath $bundlePublishPin `
            -WorkerManifestPath $manifestPath -FfmpegManifestPath $ffmpegManifest `
            -PhononManifestPath $phononManifest `
            -OutputPath $bundleManifestPath -SdkVersion $sdkActual
        Write-Host ('bundle manifest: {0} ({1} files, {2} bytes)' -f `
                $bundleManifestPath, $record.bundle.total_files, $record.bundle.total_bytes)
    }
    Invoke-Step 'verify-bundle-manifest' {
        $record = Assert-BundleManifest -Release $release -ManifestPath $bundleManifestPath
        Write-Host ('bundle manifest verified: {0} files, {1} bytes; runtime {2}; FFmpeg {3}; Phonon {4} ({5} voices); {6} pinned paths' -f `
                $record.bundle.total_files, $record.bundle.total_bytes, $record.sdk.runtime_version_pinned,
            $record.ffmpeg.version, $record.phonon.version, @($record.phonon.catalog.voices).Count, $record.pins.count)
    }

    Write-Host "Publish complete: $release"
    exit 0
}

# The real-audio tests run against the pinned tools from the cache path; the release stage is
# the same pinned pair, so the environment points at one verified copy.
$ffmpegBin = Invoke-Step 'install-ffmpeg-tools' {
    Install-FfmpegTools -ManifestPath (Join-Path $PSScriptRoot 'ffmpeg-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
}
$env:STONETEXT_FFMPEG_DIR = $ffmpegBin

Invoke-ToolStep -Name 'restore' -FilePath 'dotnet' -ArgumentList @('restore', $solution) -DeadlineSeconds 1800 -WorkingDirectory $repo
Invoke-ToolStep -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug', '--no-restore') -DeadlineSeconds 1800 -WorkingDirectory $repo
Invoke-ToolStep -Name 'format' -FilePath 'dotnet' -ArgumentList @('format', $solution, '--verify-no-changes', '--no-restore') -DeadlineSeconds 1800 -WorkingDirectory $repo

# One formatter, one linter for the PowerShell half. The pinned PSScriptAnalyzer is installed
# once beside the FFmpeg pin; the two steps never write, so a run that reports is a run that
# would pass after `build/Format-PowerShell.ps1`.
$pssaModule = Invoke-Step 'install-pssa' {
    Install-PssaModule -ManifestPath (Join-Path $PSScriptRoot 'pssa-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
}
Import-PssaModule -ModulePath $pssaModule | Out-Null
# The gate's own rejections, proven here rather than earlier: both the formatter and the linter
# resolve their rules from the pin, so a self-test before the install would need the network.
Invoke-Step 'hook-selftest' { Invoke-HookSelfTest -TempDir $paths.Temp }
$pssaSettings = Join-Path $PSScriptRoot 'PSScriptAnalyzerSettings.psd1'
Invoke-Step 'powershell-format' { Assert-PowerShellFormat -Repo $repo -Settings $pssaSettings }
Invoke-Step 'powershell-lint' { Assert-PowerShellLint -Repo $repo -Settings $pssaSettings }

Invoke-Step 'source-size' { Assert-SourceSize -Repo $repo }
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
# The verification contract's report: the four layer counts, the ratio, and the baseline it
# replaced. Printed on every Verify run and never gated, so no value here can fail the run.
Invoke-Step 'line-count' {
    Write-LineCountReport -Repo $repo -BaselinePath (Join-Path $PSScriptRoot 'line-count-baseline.json')
}
Write-Host "All checks passed. Results: $checks"
