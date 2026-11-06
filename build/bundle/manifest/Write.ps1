<#
.SYNOPSIS
    Manifest assembly: New-BundleManifest and Write-BundleManifest.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Layout.ps1. New-BundleManifest calls each section builder
    once and assembles the object; Write-BundleManifest writes it without a BOM and then proves the
    file it just wrote parses back to the same totals, because a manifest nobody can reload is not
    evidence.
#>

# Builds the complete manifest object from the release's own files. Every hash in the result
# was computed by reading the release a moment ago; the four inputs supply only which paths
# and which versions the build intended.
function New-BundleManifest {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PublishManifestPath,
        [Parameter(Mandatory)] [string]$WorkerManifestPath,
        [Parameter(Mandatory)] [string]$FfmpegManifestPath,
        [Parameter(Mandatory)] [string]$PhononManifestPath,
        [Parameter(Mandatory)] [string]$SdkVersion
    )

    if (-not (Test-Path -LiteralPath $Release -PathType Container)) { throw "release folder is missing: $Release" }
    $publishPin = Get-Content -LiteralPath $PublishManifestPath -Raw | ConvertFrom-Json
    $workerManifest = Get-Content -LiteralPath $WorkerManifestPath -Raw | ConvertFrom-Json
    $ffmpegPin = Get-Content -LiteralPath $FfmpegManifestPath -Raw | ConvertFrom-Json
    $phononPin = Get-Content -LiteralPath $PhononManifestPath -Raw | ConvertFrom-Json

    $pins = @($workerManifest.pins)
    $interpreters = @(Get-BundleInterpreterSection -Release $Release -WorkerManifest $workerManifest)
    return [ordered]@{
        schema_version = $script:BundleManifestSchemaVersion
        generated_at   = (Get-Date).ToString('o')
        generator      = 'build/bundle/BundleManifest.ps1'
        host           = Get-BundleHostIdentity
        app            = Get-BundleAppSection -Release $Release -PublishPin $publishPin
        sdk            = Get-BundleSdkSection -PublishPin $publishPin -SdkVersion $SdkVersion
        runtime_pin    = Get-BundleRuntimePinSection -Release $Release -PublishPin $publishPin
        layout         = Get-BundleLayoutSection -Release $Release -Interpreters $interpreters -PhononComponents @($phononPin.components)
        interpreters   = $interpreters
        worker_files   = @(Get-BundleWorkerSourceFiles -Release $Release)
        packages       = Get-BundlePackageSection -Release $Release -WorkerManifest $workerManifest
        patches        = @(Get-BundlePatchSection -Release $Release -WorkerManifest $workerManifest)
        models         = Get-BundleModelsSection -Release $Release -WorkerManifest $workerManifest
        ffmpeg         = Get-BundleFfmpegSection -Release $Release -FfmpegPin $ffmpegPin
        phonon         = Get-BundlePhononSection -Release $Release -PhononPin $phononPin
        bundle         = Get-BundleTotals -Release $Release
        pins           = [ordered]@{ count = $pins.Count; source = 'worker-manifest.json' }
    }
}

# Writes the manifest into the release without a BOM, then proves the file it just wrote
# parses back to the same totals: a manifest nobody can reload is not evidence.
function Write-BundleManifest {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PublishManifestPath,
        [Parameter(Mandatory)] [string]$WorkerManifestPath,
        [Parameter(Mandatory)] [string]$FfmpegManifestPath,
        [Parameter(Mandatory)] [string]$PhononManifestPath,
        [Parameter(Mandatory)] [string]$OutputPath,
        [Parameter(Mandatory)] [string]$SdkVersion
    )

    $document = New-BundleManifest -Release $Release -PublishManifestPath $PublishManifestPath `
        -WorkerManifestPath $WorkerManifestPath -FfmpegManifestPath $FfmpegManifestPath `
        -PhononManifestPath $PhononManifestPath -SdkVersion $SdkVersion

    $json = $document | ConvertTo-Json -Depth 12
    $parent = Split-Path -Parent $OutputPath
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false
    [System.IO.File]::WriteAllText($OutputPath, $json, $utf8)
    $diskIndex = @(Get-BundleDiskIndex -Release $Release)
    $sidecarDir = Split-Path -Parent $OutputPath
    $sidecarPath = if ($sidecarDir) { Join-Path $sidecarDir $script:BundleMtimeSidecarFileName } else { $script:BundleMtimeSidecarFileName }
    Write-BundleMtimeSidecar -DiskIndex $diskIndex -OutputPath $sidecarPath

    $reloaded = Get-Content -LiteralPath $OutputPath -Raw | ConvertFrom-Json
    if ([int]$reloaded.schema_version -ne $script:BundleManifestSchemaVersion) {
        throw "the written bundle manifest reads back schema_version $($reloaded.schema_version), expected $($script:BundleManifestSchemaVersion)."
    }
    if ([long]$reloaded.bundle.total_bytes -ne [long]$document.bundle.total_bytes) {
        throw "the written bundle manifest reads back total_bytes $($reloaded.bundle.total_bytes), recorded $($document.bundle.total_bytes)."
    }
    return $reloaded
}
