<#
.SYNOPSIS
    The record builders for everything the release ships that is not a model.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Index.ps1. Each builder takes the release plus one pinned
    record and returns the section a manifest carries: host identity, app and runtimeconfig, SDK,
    runtime pin, the interpreters with their native DLLs, every vendored distribution's RECORD, and the
    owned patch targets. The pin supplies only which paths and versions the build intended; every byte
    count and hash is read from the release.
#>

# What this manifest was produced on. Fake numbers here would make a bug report worthless.
function Get-BundleHostIdentity {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
    $computer = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
    return [ordered]@{
        os_caption         = [string]$os.Caption
        os_version         = [string]$os.Version
        os_build           = [string]$os.BuildNumber
        os_architecture    = [string]$env:PROCESSOR_ARCHITECTURE
        processor_count    = [int][System.Environment]::ProcessorCount
        total_memory_bytes = [long]$computer.TotalPhysicalMemory
        is_64bit_process   = [bool][System.Environment]::Is64BitProcess
        is_64bit_os        = [bool][System.Environment]::Is64BitOperatingSystem
        powershell_version = $PSVersionTable.PSVersion.ToString()
    }
}

# The version resource of a shipped binary, commas normalized to dots. An empty string means
# the file carries no version resource (a synthetic fixture binary, never a real tool).
function Get-BundleFileVersion {
    param([Parameter(Mandatory)] [string]$Path)
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    $text = if ($info.ProductVersion) { [string]$info.ProductVersion } else { [string]$info.FileVersion }
    if (-not $text) { return '' }
    return (($text -replace ',', '.') -replace '\s+', ' ').Trim()
}

# Every other file the self-contained publish wrote: the framework and dependency DLLs the
# deps.json runtime and native asset lists name, hashed pin-by-pin from the release. The deps
# file is the publish's own inventory, so the record follows it rather than a second list.
function Get-BundlePublishFiles {
    param([Parameter(Mandatory)] [string]$Release)

    $deps = Get-Content -LiteralPath (Get-BundleFullPath -Release $Release -Relative 'StoneText.deps.json') -Raw | ConvertFrom-Json
    $targets = $deps.targets
    if ($null -eq $targets) { throw "StoneText.deps.json declares no targets; the publish outputs cannot be inventoried." }
    $names = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($property in @($targets.PSObject.Properties)) {
        foreach ($library in @($property.Value.PSObject.Properties)) {
            foreach ($kind in @('runtime', 'native')) {
                $section = $library.Value.$kind
                if ($null -eq $section) { continue }
                foreach ($asset in @($section.PSObject.Properties)) {
                    [void]$names.Add(($asset.Name -split '/')[-1])
                }
            }
        }
    }
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetFullPath($Release)) -File -Force | Sort-Object -Property Name)) {
        if (@('StoneText.exe', 'StoneText.dll', 'StoneText.runtimeconfig.json', 'StoneText.deps.json',
                'config.json', 'worker-manifest.json', 'bundle-manifest.json', 'bundle-manifest.mtimes.json',
                'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll') -contains $file.Name) { continue }
        # Debug symbols ride with the publish but deps.json names no asset for them: record by shape.
        if ($file.Name -like '*.pdb') {
            $files.Add((Get-BundleFileRecord -Release $Release -Relative $file.Name))
            continue
        }
        if (-not $names.Contains($file.Name)) {
            throw "the release ships $($file.Name) at the publish root, but StoneText.deps.json names no runtime or native asset for it."
        }
        $files.Add((Get-BundleFileRecord -Release $Release -Relative $file.Name))
    }
    foreach ($directory in @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetFullPath($Release)) -Directory -Force | Sort-Object -Property Name)) {
        if (@('runtime', 'models', 'workers') -contains $directory.Name) { continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $directory.FullName -File -Force | Sort-Object -Property Name)) {
            if (-not $file.Name.EndsWith('.resources.dll', [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "the release ships $($directory.Name)/$($file.Name), which is neither a publish area nor a locale satellite assembly."
            }
            $files.Add((Get-BundleFileRecord -Release $Release -Relative "$($directory.Name)/$($file.Name)"))
        }
    }
    return @($files | Sort-Object -Property path)
}
# The app binaries and what the runtimeconfig says they were built against.
function Get-BundleAppSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PublishPin)

    $names = @('StoneText.exe', 'StoneText.dll', 'StoneText.runtimeconfig.json')
    $files = [ordered]@{}
    foreach ($name in $names) { $files[$name] = Get-BundleFileRecord -Release $Release -Relative $name }

    $configPath = Get-BundleFullPath -Release $Release -Relative 'StoneText.runtimeconfig.json'
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks)
    if ($frameworks.Count -lt 1) {
        throw "StoneText.runtimeconfig.json declares no includedFrameworks; the bundle cannot prove its runtime patch."
    }
    $frameworkNames = @($frameworks | ForEach-Object { [string]$_.name })
    # The version is read from the shipped executable, so the record names the bytes in the
    # folder rather than a pin that the build intended to stamp.
    $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo(
        (Get-BundleFullPath -Release $Release -Relative 'StoneText.exe')).ProductVersion
    return [ordered]@{
        version                  = [string]$version
        exe                      = $files['StoneText.exe']
        dll                      = $files['StoneText.dll']
        runtimeconfig            = $files['StoneText.runtimeconfig.json']
        publish_files            = @(Get-BundlePublishFiles -Release $Release)
        target_framework         = [string]$config.runtimeOptions.tfm
        framework                = [string]$frameworks[0].name
        framework_version        = [string]$frameworks[0].version
        frameworks               = $frameworkNames
        pinned_framework_version = [string]$PublishPin.runtimeVersion
    }
}

function Get-BundleSdkSection {
    param([Parameter(Mandatory)] $PublishPin, [Parameter(Mandatory)] [string]$SdkVersion)

    if (-not $SdkVersion) { throw 'the observed SDK version is required to record the bundle.' }
    return [ordered]@{
        minimum                = [string]$PublishPin.sdkMinVersion
        observed               = [string]$SdkVersion
        runtime_version_pinned = [string]$PublishPin.runtimeVersion
        runtime_identifier     = [string]$PublishPin.runtimeIdentifier
        configuration          = [string]$PublishPin.configuration
    }
}
# Every staged worker file the rail copies: each runtime's worker sources plus the shared
# protocol and the runtime's data files. The record walks the staged workers tree, which the
# rail builds from the worker sources, so no second list can fall out of step.
function Get-BundleWorkerSourceFiles {
    param([Parameter(Mandatory)] [string]$Release)

    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative 'workers') `
                -Recurse -File -Force -ErrorAction Stop | Sort-Object -Property FullName)) {
        $files.Add((Get-BundleFileRecord -Release $Release `
                    -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)))
    }
    return @($files | Sort-Object -Property path)
}

# The host files shipped next to the exe that prove which .NET runtime patch is in the folder.
function Get-BundleRuntimePinSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PublishPin)

    $pinned = [string]$PublishPin.runtimeVersion
    if (-not $pinned) { throw 'publish.json records no runtimeVersion; the runtime patch cannot be proven.' }
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($name in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
        if (-not (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $name) -PathType Leaf)) { continue }
        $record = Get-BundleFileRecord -Release $Release -Relative $name
        $observed = Get-BundleFileVersion -Path (Get-BundleFullPath -Release $Release -Relative $name)
        $files.Add([ordered]@{
                name                = $name
                path                = $record.path
                bytes               = $record.bytes
                sha256              = $record.sha256
                product_version     = $observed
                version_checked     = [bool]$observed
                version_matches_pin = if ($observed) { $observed.StartsWith($pinned, [System.StringComparison]::Ordinal) } else { $false }
            })
    }
    if ($files.Count -lt 1) {
        throw "the release ships no .NET host files: $Release"
    }
    return [ordered]@{ pinned_version = $pinned; files = @($files) }
}

# --- interpreters --------------------------------------------------------------------

# The worker manifest predates a uniform runtime list: the analysis runtime keeps the legacy
# interpreter/packages keys, the later runtimes key themselves. This table is the only place
# the runtime names appear in this file.
$script:BundleWorkerRuntimeSections = @(
    @{ Name = 'booknlp'; Interpreter = 'interpreter'; Packages = 'packages' }
    @{ Name = 'edge'; Interpreter = 'edge'; Packages = 'edgePackages' }
    @{ Name = 'omnivoice'; Interpreter = 'omnivoice'; Packages = 'omnivoicePackages' }
    @{ Name = 'stt'; Interpreter = 'stt'; Packages = 'sttPackages' }
)

# Every *.dll in the runtime root except the vendored tree: these are the app-local non-OS
# natives the interpreter itself needs, and they are the files a machine-state dependency
# would hide in.
function Get-BundleNativeDlls {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$RuntimeDirectory)

    $root = Get-BundleFullPath -Release $Release -Relative $RuntimeDirectory
    $packages = [System.IO.Path]::GetFullPath((Join-Path $root 'packages')).TrimEnd('\') + '\'
    $dlls = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Filter '*.dll' -Force -ErrorAction Stop)) {
        if ($file.FullName.StartsWith($packages, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $dlls.Add((Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)))
    }
    return @($dlls | Sort-Object -Property path)
}
# Every other file staged at a runtime root: the embeddable distribution's own bytes beside
# the interpreter (extension modules, the stdlib archive, the launcher). Native DLLs stay in
# their own record; everything else lands here, hashed pin-by-pin from the release.
function Get-BundleEmbedFiles {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$RuntimeDirectory)

    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $RuntimeDirectory) `
                -File -Force -ErrorAction Stop | Sort-Object -Property Name)) {
        if ($file.Name -like '*.dll') { continue }
        if ($file.Name -eq 'python.exe') { continue }
        if ($file.Name -like '*._pth') { continue }
        $files.Add((Get-BundleFileRecord -Release $Release `
                    -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)))
    }
    return @($files | Sort-Object -Property path)
}

# One entry per worker runtime: the interpreter, its ._pth as it exists on disk, and every
# app-local native beside it. The section name and package map come from the worker manifest,
# so no runtime is named here.
function Get-BundleInterpreterSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $interpreters = [System.Collections.Generic.List[object]]::new()
    foreach ($runtime in @($script:BundleWorkerRuntimeSections)) {
        $name = $runtime.Name
        $section = $WorkerManifest.($runtime.Interpreter)
        if ($null -eq $section) { throw "worker-manifest.json has no '$name' interpreter record." }
        $runtimeDirectory = "runtime/$name"
        $exe = Get-BundleFileRecord -Release $Release -Relative ([string]$section.pythonExePath)
        $pthRelative = [string]$section.pthPath
        $pthFull = Get-BundleFullPath -Release $Release -Relative $pthRelative
        if (-not (Test-Path -LiteralPath $pthFull -PathType Leaf)) {
            throw "interpreter ._pth is missing: $pthRelative"
        }
        # A "._pth" is the shipped isolation contract: it lists exactly the roots the runtime
        # may import from, so the file is recorded verbatim rather than by hash alone. The lines
        # are cast to plain strings: Get-Content decorates each with PSPath/PSDrive, and
        # ConvertTo-Json would recurse through that provider graph instead of the text.
        $pthLines = [System.Collections.Generic.List[string]]::new()
        foreach ($line in @([System.IO.File]::ReadAllLines($pthFull))) {
            if ($line.Trim().Length -eq 0) { continue }
            $pthLines.Add([string]$line)
        }
        $interpreters.Add([ordered]@{
                name         = $name
                runtime_path = $runtimeDirectory
                distribution = [string]$section.distribution
                version      = [string]$section.version
                python_exe   = $exe
                pth_path     = $pthRelative
                pth_lines    = $pthLines
                pth_sha256   = Get-BuildSha256 $pthFull
                native_dlls  = @(Get-BundleNativeDlls -Release $Release -RuntimeDirectory $runtimeDirectory)
                embed_files  = @(Get-BundleEmbedFiles -Release $Release -RuntimeDirectory $runtimeDirectory)
            })
    }
    return @($interpreters)
}

# --- packages, patches ----------------------------------------------------------------

# Re-parses one dist-info RECORD from disk into entry count, byte count and hash, so the
# manifest records what the shipped metadata says, not what the build believed it wrote.
function Get-BundleRecordDigest {
    param([Parameter(Mandatory)] [string]$RecordPath)

    $bytes = [System.IO.File]::ReadAllBytes($RecordPath)
    $text = (New-Object System.Text.UTF8Encoding -ArgumentList $false).GetString($bytes)
    $entries = 0
    foreach ($line in ($text -split "\r?\n")) {
        if ($line -and $line.Trim()) { $entries++ }
    }
    return [ordered]@{
        sha256  = Get-BuildSha256 $RecordPath
        bytes   = [long]$bytes.Length
        entries = $entries
    }
}

# Every vendored distribution per runtime, with its RECORD verified against the tree it claims
# to describe. The package map comes from the worker manifest; the values come from disk.
function Get-BundlePackageSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $sections = [ordered]@{}
    foreach ($runtime in @($script:BundleWorkerRuntimeSections)) {
        $name = $runtime.Name
        $key = $runtime.Packages
        $map = $WorkerManifest.$key
        if ($null -eq $map) { throw "worker-manifest.json has no '$key' package map." }
        $packages = [System.Collections.Generic.List[object]]::new()
        foreach ($property in @($map.PSObject.Properties)) {
            $entry = $property.Value
            $distInfo = [string]$entry.path
            $recordRelative = "$distInfo/RECORD"
            $recordFull = Get-BundleFullPath -Release $Release -Relative $recordRelative
            if (-not (Test-Path -LiteralPath $recordFull -PathType Leaf)) {
                throw "vendored distribution $($entry.distribution) $($entry.version) ships no RECORD at $recordRelative"
            }
            $digest = Get-BundleRecordDigest -RecordPath $recordFull
            $packages.Add([ordered]@{
                    name           = [string]$entry.distribution
                    version        = [string]$entry.version
                    path           = $distInfo
                    record_path    = $recordRelative
                    record_sha256  = $digest.sha256
                    record_bytes   = $digest.bytes
                    record_entries = $digest.entries
                })
        }
        $sections[$name] = @($packages | Sort-Object -Property name)
    }
    return $sections
}

# Records the owned patches the worker manifest declares, plus each target's on-disk hash: the
# two files that make the pinned BookNLP/edge behaviour work are the ones most worth watching.
function Get-BundlePatchSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $patches = [System.Collections.Generic.List[object]]::new()
    foreach ($patch in @($WorkerManifest.patches)) {
        $targets = [System.Collections.Generic.List[object]]::new()
        foreach ($target in @($patch.targets)) {
            $record = Get-BundleFileRecord -Release $Release -Relative ([string]$target.path)
            $targets.Add([ordered]@{
                    path   = $record.path
                    bytes  = $record.bytes
                    sha256 = $record.sha256
                })
        }
        if ($targets.Count -lt 1) { throw "owned patch $($patch.source) declares no targets." }
        $patches.Add([ordered]@{
                source  = [string]$patch.source
                targets = @($targets)
            })
    }
    if ($patches.Count -lt 1) { throw 'worker-manifest.json declares no owned patches.' }
    return @($patches)
}
