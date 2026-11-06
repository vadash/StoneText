<#
.SYNOPSIS
    Contained build/check/publish runner for StoneText.

.DESCRIPTION
    Loads build/BuildHarness.ps1, which redirects every tool cache, temp, and home variable
    into the repository's two work roots BEFORE any tool runs: .work/cache survives scratch
    clears and .work/scratch holds this run's output. Every child starts through
    build/core/ProcessRunner.ps1 with a finite positive wall-clock deadline and kill-on-close job
    ownership: expiry terminates the whole process tree and is a named failure — never a
    success, a report, or a partial result. Run this script from a background or hidden CLI so
    nothing ever steals focus from the user's active window.

    Modes:
      Verify  - restore, build, format verification, fast test tier (Tier!=Slow).
                Add -Slow -EndOfBigTicket to also run the slow tier (Tier=Slow) after the fast
                tier. The slow tier runs once at the end of a big ticket, never on every edit.
      Publish - self-contained win-x64 folder publish into .work/scratch/release/StoneText-win-x64,
                then staging and exact-path verification of the pinned worker bundle. Both stages
                live in build/bundle/WorkerBundle.ps1. A missing worker bundle is rebuilt from the
                cached artifacts first. Publish is manual-only: pass -Manual. It is the only
                release path; Verify, the pre-push fast lane, and smoke never publish.

    Invalid combinations refuse by name before the harness loads, because a mistaken publish
    must cost milliseconds and touch no .work state: Publish without -Manual, -Manual with
    Verify, -Slow with Publish, -Slow without -EndOfBigTicket, and -EndOfBigTicket alone.

    Clear this run's scratch output with build/Invoke-Check.ps1 -Clear (fast robocopy pass). The cache
    root survives; build/Invoke-Check.ps1 -Clear -Force clears it too after printing the re-download cost.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Verify -Slow -EndOfBigTicket

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Checks.ps1 -Mode Publish -Manual
#>
[CmdletBinding()]
param(
    [ValidateSet('Verify', 'Publish')]
    [string]$Mode = 'Verify',
    [switch]$Slow,
    [switch]$EndOfBigTicket,
    [switch]$Manual
)

$ErrorActionPreference = 'Stop'

# These guards run before the harness dot-source below: a refusal must not create work roots,
# redirect tool caches, or start a child. Each invalid combination has one named refusal.
if ($Mode -eq 'Publish' -and -not $Manual) {
    throw 'Invoke-Checks -Mode Publish is manual-only: pass -Manual. Verify, the pre-push fast lane, and smoke never publish.'
}
if ($Manual -and $Mode -ne 'Publish') {
    throw '-Manual asks for a publish; it is not valid with -Mode Verify.'
}
if ($Slow -and $Mode -eq 'Publish') {
    throw '-Slow is the Verify slow tier; it is not valid with -Mode Publish.'
}
if ($Slow -and -not $EndOfBigTicket) {
    throw '-Slow needs -EndOfBigTicket: the slow tier runs once at the end of a big ticket, not on every edit.'
}
if ($EndOfBigTicket -and -not $Slow) {
    throw '-EndOfBigTicket names the run that closes a big ticket; it is only valid with -Slow.'
}

# The harness sets every tool environment variable before the first child runs, and loads the
# one bounded process runner.
. (Join-Path $PSScriptRoot 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'smoke/ScenarioRegistry.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerRuntimeRail.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerInstall.ps1')
. (Join-Path $PSScriptRoot 'bundle/WorkerBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/FfmpegBundle.ps1')
. (Join-Path $PSScriptRoot 'bundle/PhononBundle.ps1')
. (Join-Path $PSScriptRoot 'phonon-cuda/PhononCuda.ps1')
. (Join-Path $PSScriptRoot 'bundle/BundleManifest.ps1')
. (Join-Path $PSScriptRoot 'tools/ContainmentProbe.ps1')
. (Join-Path $PSScriptRoot 'checks/LineCount.ps1')
. (Join-Path $PSScriptRoot 'checks/SourceSize.ps1')
. (Join-Path $PSScriptRoot 'checks/Pssa.ps1')
. (Join-Path $PSScriptRoot 'checks/Hook.ps1')
$paths = Initialize-BuildHarness -EntryPoint 'checks'
$repo = $paths.Repo
$work = $paths.Work
$checks = $paths.ScratchChecks
$temp = $paths.Temp

$manifest = Get-Content (Join-Path $PSScriptRoot 'publish.json') -Raw | ConvertFrom-Json
$solution = Join-Path $repo 'StoneText.slnx'

Invoke-ToolStep -Name 'dotnet-version' -FilePath 'dotnet' -ArgumentList '--version' -DeadlineSeconds 120 -StdoutFile (Join-Path $temp 'dotnet-version.out') | Out-Null
$sdkActual = (Get-Content (Join-Path $temp 'dotnet-version.out') -Raw).Trim()
$sdkMinimum = [string]$manifest.sdkMinVersion
Write-Host "dotnet SDK: $sdkActual (accepted 10.x at or above $sdkMinimum)"
Assert-BuildSdkVersion -Version $sdkActual -Minimum $sdkMinimum -Context "Invoke-Checks -Mode $Mode"

if ($Mode -ne 'Publish') {
    # Permanent deadline proof: a fixture child/grandchild must die with the runner's deadline.
    Invoke-Step 'process-tree-runner-selftest' { Invoke-TreeRunnerSelfTest }
    Invoke-Step 'build-clear-selftest' { Invoke-BuildClearSelfTest }
    Invoke-Step 'build-clear-trash-selftest' { Invoke-BuildClearTrashSelfTest -TempDir $paths.Temp }
    Invoke-Step 'build-harness-selftest' { Invoke-BuildHarnessSelfTest -TempDir $paths.Temp }
    Invoke-Step 'evidence-recorder-selftest' { Invoke-EvidenceRecorderSelfTest -TempDir $paths.Temp }
    Invoke-Step 'verdict-suite' { Invoke-VerdictSuite }
    Invoke-Step 'verdicts-selftest' { Invoke-VerdictsSelfTest }
    Invoke-Step 'smoke-flow-parts-selftest' { Invoke-SmokeFlowPartsSelfTest -TempDir $paths.Temp }
    Invoke-Step 'bundle-manifest-selftest' { Invoke-BundleManifestSelfTest -TempDir $paths.Temp }
    Invoke-Step 'phonon-bundle-selftest' { Invoke-PhononBundleSelfTest -TempDir $paths.Temp }
    Invoke-Step 'phonon-cuda-pin-selftest' { Invoke-PhononCudaPinSelfTest -TempDir $paths.Temp }
    Invoke-Step 'worker-manifest-spacy-pin-selftest' {
        $workerManifest = Get-Content (Join-Path $PSScriptRoot 'worker-manifest.json') -Raw | ConvertFrom-Json
        $pins = Get-WorkerPins
        Assert-WorkerManifestSpacyPin -WorkerManifest $workerManifest -Pins $pins
        Invoke-WorkerManifestSpacyPinSelfTest -WorkerManifest $workerManifest -Pins $pins
    }
    Invoke-Step 'console-script-strip-selftest' { Invoke-VendoredConsoleScriptsSelfTest -TempDir $paths.Temp }
    Invoke-Step 'containment-probe-selftest' { Invoke-ContainmentProbeSelfTest -TempDir $paths.Temp }
    Invoke-Step 'hardlink-selftest' { Invoke-HardLinkSelfTest -TempDir $paths.Temp }
}

if ($Mode -eq 'Publish') {
    # This body is the two-key door: -Mode Publish -Manual. The guard above refuses a bare
    # -Mode Publish before the harness loads, so no other entry point can reach a release.
    # The rule every staged link depends on, proven before the first link into the release.
    Invoke-Step 'hardlink-selftest' { Invoke-HardLinkSelfTest -TempDir $paths.Temp }
    $release = Join-Path $repo $manifest.output
    # Delete-and-replace: the portable bundle links from these bytes, and ADR-0009 permits a link
    # only from a source that is never rewritten in place. Clearing first also means no stale file
    # from an earlier publish can survive into the manifest totals. The trash pass clears the
    # checks temp litter alongside test-run and compiler litter, so repeated publishes stay bounded.
    Invoke-Step 'clear-staging-trash' { Clear-BuildStagingTrash -EntryPoint 'checks' }
    Invoke-Step 'clear-release' { Remove-BuildChildren -Root $paths.ScratchRelease }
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
            -ManifestPath $manifestPath -Downloads $paths.CacheDownloads -TempDir $temp -WorkRoot $work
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
        $record | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $checks 'phonon-staging.json') -Encoding UTF8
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
        $phononComponents = @($record.phonon.components)
        $phononVoices = 0
        foreach ($component in $phononComponents) { $phononVoices += @($component.catalog.voices).Count }
        $phononIds = ($phononComponents | ForEach-Object { [string]$_.id }) -join ', '
        Write-Host ('bundle manifest verified: {0} files, {1} bytes; runtime {2}; FFmpeg {3}; Phonon components {4} ({5}) with {6} voices; {7} pinned paths' -f `
                $record.bundle.total_files, $record.bundle.total_bytes, $record.sdk.runtime_version_pinned,
            $record.ffmpeg.version, $phononComponents.Count, $phononIds, $phononVoices, $record.pins.count)
    }

    Invoke-Step 'assert-no-reparse-points' { Assert-BuildNoReparsePoints -Root $release }

    Write-Host "Publish complete: $release"
    Write-Host "Exe: $exe"
    exit 0
}

# The downloader and the application build live in one script; this gate calls it with -AppOnly
# so it fetches only what the build and its tests need. The pinned tools then come from the same
# cache path the release stage uses, so the environment points at one verified copy.
Invoke-ToolStep -Name 'invoke-build' -FilePath (Get-PowerShellHostPath) -ArgumentList @(
    '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
    '-File', (Join-Path $PSScriptRoot 'Invoke-Build.ps1'), '-AppOnly') `
    -DeadlineSeconds 2400 -WorkingDirectory $repo | Out-Null
$env:STONETEXT_FFMPEG_DIR = Join-Path $paths.CacheVendor 'ffmpeg/bin'

Invoke-ToolStep -Name 'format' -FilePath 'dotnet' -ArgumentList @('format', $solution, '--verify-no-changes', '--no-restore') -DeadlineSeconds 1800 -WorkingDirectory $repo

# One formatter, one linter for the PowerShell half. The pinned PSScriptAnalyzer is installed
# once beside the FFmpeg pin; the two steps never write, so a run that reports is a run that
# would pass after `build/checks/Format-PowerShell.ps1`.
$pssaModule = Invoke-Step 'install-pssa' {
    Install-PssaModule -ManifestPath (Join-Path $PSScriptRoot 'pssa-manifest.json') `
        -Downloads $paths.CacheDownloads -Vendor $paths.CacheVendor
}
Import-PssaModule -ModulePath $pssaModule | Out-Null
# The gate's own rejections, proven here rather than earlier: both the formatter and the linter
# resolve their rules from the pin, so a self-test before the install would need the network.
Invoke-Step 'hook-selftest' { Invoke-HookSelfTest -TempDir $paths.Temp }
$pssaSettings = Join-Path $PSScriptRoot 'checks/PSScriptAnalyzerSettings.psd1'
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
