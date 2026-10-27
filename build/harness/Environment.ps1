<#
.SYNOPSIS
    Prepares the work roots for one entry point and redirects the tool environment into them.

.DESCRIPTION
    Loaded third by build/BuildHarness.ps1, after build/harness/Layout.ps1 has defined
    Get-BuildLayout, Move-BuildLegacyPath and Assert-BuildContained.

    This is the only part that assigns $script:BuildHarness, the per-run record that
    Invoke-BuildRobocopy (Runner.ps1) reads for its capture directory. The assignment lives in
    the function, so the record exists exactly when an entry point has initialized the harness;
    until then the reader falls back to the layout's temp root.
#>

<#
.SYNOPSIS
    Prepares the work roots for one entry point and redirects the tool environment into them.

.PARAMETER EntryPoint
    The calling entry point. It selects the per-entry-point temp directory
    (scratch/tmp/<EntryPoint>).

.OUTPUT
    The layout object plus EntryPoint and Temp fields.
#>
function Initialize-BuildHarness {
    param(
        [Parameter(Mandatory)]
        [ValidateSet('checks', 'worker-bundle', 'smoke', 'containment', 'format', 'hook')]
        [string]$EntryPoint
    )

    $layout = Get-BuildLayout
    $temp = Join-Path $layout.TempRoot $EntryPoint
    New-Item -ItemType Directory -Force -Path $layout.Cache, $layout.Scratch | Out-Null

    # Legacy single-root paths move into the split layout. The destinations are created after
    # this loop, so each move sees a genuinely absent destination and never nests inside it.
    foreach ($move in @(
            @{ source = 'downloads'; destination = $layout.CacheDownloads }
            @{ source = 'nuget'; destination = $layout.CacheNuget }
            @{ source = 'nuget-http'; destination = $layout.CacheNugetHttp }
            @{ source = 'dotnet-home'; destination = $layout.CacheDotnetHome }
            @{ source = 'python'; destination = $layout.CachePython }
            @{ source = 'build/vendor'; destination = $layout.CacheVendor }
            @{ source = 'build/vendor-edge'; destination = $layout.CacheVendorEdge }
            @{ source = '.dotnet'; destination = (Join-Path $layout.CacheDotnetHome '.dotnet') }
            @{ source = 'tmp'; destination = (Join-Path $layout.TempRoot 'legacy') }
            @{ source = 'checks'; destination = $layout.ScratchChecks }
            @{ source = 'release'; destination = $layout.ScratchRelease }
            @{ source = 'worker-bundle'; destination = $layout.ScratchWorkerBundle }
            @{ source = 'smoke'; destination = $layout.ScratchSmoke }
            @{ source = 'test-run'; destination = $layout.ScratchTestRun }
            @{ source = 'probe'; destination = $layout.ScratchProbe }
            @{ source = 'containment'; destination = $layout.ScratchContainment }
            @{ source = 'obj'; destination = $layout.ScratchObj }
            @{ source = 'bin'; destination = $layout.ScratchBin }
            @{ source = 'agent'; destination = $layout.ScratchAgent }
            @{ source = 'build/spacy-model'; destination = (Join-Path $layout.TempRoot 'legacy/build-spacy-model') }
        )) {
        Move-BuildLegacyPath -Source (Join-Path $layout.Work $move.source) -Destination $move.destination
    }
    $legacyBuild = Join-Path $layout.Work 'build'
    if ((Test-Path -LiteralPath $legacyBuild) -and @(Get-ChildItem -LiteralPath $legacyBuild -Force).Count -eq 0) {
        Remove-Item -LiteralPath $legacyBuild
    }

    $directories = @(
        $layout.CacheDownloads, $layout.CachePip, $layout.CacheHf, $layout.CacheNuget,
        $layout.CacheNugetHttp, $layout.CacheDotnetHome, $layout.CachePython,
        $layout.CacheVendor, $layout.CacheVendorEdge,
        $layout.ScratchChecks, $layout.ScratchRelease, $layout.ScratchWorkerBundle,
        $layout.ScratchSmoke, $layout.ScratchTestRun, $layout.ScratchProbe,
        $layout.ScratchContainment,
        $layout.ScratchObj, $layout.ScratchBin, $layout.ScratchAgent,
        $layout.TempRoot, $temp, (Join-Path $temp 'dotnet-bundle'))
    foreach ($directory in $directories) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $managed = [ordered]@{
        TEMP                           = $temp
        TMP                            = $temp
        DOTNET_CLI_HOME                = $layout.CacheDotnetHome
        DOTNET_BUNDLE_EXTRACT_BASE_DIR = (Join-Path $temp 'dotnet-bundle')
        NUGET_PACKAGES                 = $layout.CacheNuget
        NUGET_HTTP_CACHE_PATH          = $layout.CacheNugetHttp
        PIP_CACHE_DIR                  = $layout.CachePip
        HF_HOME                        = $layout.CacheHf
        HF_HUB_CACHE                   = (Join-Path $layout.CacheHf 'hub')
    }
    foreach ($name in $managed.Keys) {
        Assert-BuildContained -Name $name -Path $managed[$name] -Cache $layout.Cache -Scratch $layout.Scratch
        Set-Item -Path "env:$name" -Value $managed[$name]
    }
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:PIP_DISABLE_PIP_VERSION_CHECK = '1'
    $env:PIP_NO_COMPILE = '1'
    $env:PYTHONDONTWRITEBYTECODE = '1'

    # Invoke-BuildRobocopy reads the initialized harness to place its capture files.
    $script:BuildHarness = [pscustomobject]@{ EntryPoint = $EntryPoint; Temp = $temp; Layout = $layout }
    Write-Host "Build harness [$EntryPoint]: cache $($layout.Cache); scratch $($layout.Scratch); temp $temp"

    $result = $layout | Select-Object *
    $result | Add-Member -NotePropertyName EntryPoint -NotePropertyValue $EntryPoint
    $result | Add-Member -NotePropertyName Temp -NotePropertyValue $temp
    return $result
}
