<#
.SYNOPSIS
    One spec-driven assembly rail for the worker runtimes.

.DESCRIPTION
    The rail owns every assembly step, in one place, for every worker runtime. Runtime
    differences live as data in build/WorkerRuntimes.ps1; this file contains no runtime name
    and never branches on one.

    Get-WorkerRuntimePlan is pure: it expands spec templates from the bundle context and the
    pin table, and returns the ordered step records without touching the file system or
    starting a child. Invoke-WorkerRuntimeAssembly executes that plan.

    Placeholders in spec strings: {{Name}} reads a context key, {{Pin:file.whl}} reads the
    pinned SHA-256 of that download. The rail adds {{Vendor}} itself, resolved from the spec's
    VendorDir template, so every later step names the same tree.
#>
$script:WorkerRuntimeRailSource = $PSCommandPath
. (Join-Path $PSScriptRoot 'WorkerRuntimes.ps1')

function Expand-WorkerRuntimeTemplate {
    param(
        [AllowNull()] [string]$Value,
        [hashtable]$Context,
        [hashtable]$Pins
    )

    if ($null -eq $Value) { return $null }
    $result = $Value
    while ($true) {
        $match = [regex]::Match($result, '\{\{Pin:(?<name>[^}]+)\}\}')
        if (-not $match.Success) { break }
        $name = $match.Groups['name'].Value
        if (-not $Pins.ContainsKey($name)) { throw "worker runtime rail: unknown pin '$name'." }
        $result = $result.Substring(0, $match.Index) + [string]$Pins[$name].sha256 +
            $result.Substring($match.Index + $match.Length)
    }
    while ($true) {
        $match = [regex]::Match($result, '\{\{(?<key>[A-Za-z][A-Za-z0-9]*)\}\}')
        if (-not $match.Success) { break }
        $key = $match.Groups['key'].Value
        if (-not $Context.ContainsKey($key)) { throw "worker runtime rail: unknown context key '$key'." }
        $result = $result.Substring(0, $match.Index) + [string]$Context[$key] +
            $result.Substring($match.Index + $match.Length)
    }
    if ($result.Contains('{{')) { throw "worker runtime rail: unexpanded placeholder in '$Value'." }
    return $result
}

function Expand-WorkerRuntimeList {
    param(
        [object[]]$Values,
        [hashtable]$Context,
        [hashtable]$Pins
    )

    return @(foreach ($value in @($Values)) {
            Expand-WorkerRuntimeTemplate -Value ([string]$value) -Context $Context -Pins $Pins
        })
}

<#
.SYNOPSIS
    True when every package the constraints file pins is present in the vendor tree at that
    exact version.

.DESCRIPTION
    The resolve step used to skip on one guard folder, so a vendor tree missing any other
    pinned package (or carrying the wrong version) was reused silently. The constraints file
    names the tested set, so its satisfied state is the only honest skip signal.

.PARAMETER Vendor
    The resolved vendor tree.

.PARAMETER ConstraintsFile
    The pinned requirements file (name==version lines; comments and blanks ignored).
#>
function Test-WorkerRuntimeConstraintsSatisfied {
    param(
        [Parameter(Mandatory)] [string]$Vendor,
        [Parameter(Mandatory)] [string]$ConstraintsFile
    )

    if (-not (Test-Path -LiteralPath $Vendor -PathType Container)) { return $false }
    if (-not (Test-Path -LiteralPath $ConstraintsFile -PathType Leaf)) { return $false }

    $distInfos = @(Get-ChildItem -LiteralPath $Vendor -Directory -Filter '*.dist-info' -Force |
            ForEach-Object { $_.Name })
    foreach ($line in @(Get-Content -LiteralPath $ConstraintsFile)) {
        $trimmed = $line.Trim()
        if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
        if ($trimmed -notmatch '^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)==(?<version>[0-9][^;\s]*)$') {
            return $false
        }
        $expected = ($matches['name'] -replace '-', '_') + '-' + $matches['version'] + '.dist-info'
        $present = @($distInfos | Where-Object { [string]::Equals($_, $expected, [System.StringComparison]::OrdinalIgnoreCase) })
        if ($present.Count -eq 0) { return $false }
    }
    return $true
}

function Get-WorkerRuntimePlan {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] [hashtable]$Context,
        [Parameter(Mandatory)] [hashtable]$Pins
    )

    $expand = @{}
    foreach ($key in $Context.Keys) { $expand[$key] = [string]$Context[$key] }
    $vendor = Expand-WorkerRuntimeTemplate -Value $Spec.VendorDir -Context $expand -Pins $Pins
    $expand['Vendor'] = $vendor
    $constraintsFile = ''
    if ($Spec.ContainsKey('Constraints') -and $Spec.Constraints) {
        $constraintsFile = Join-Path $expand['Repo'] ([string]$Spec.Constraints)
        $expand['ConstraintsFile'] = $constraintsFile
    }
    $runtimeDir = $expand['Runtime']
    $workersDir = $expand['Workers']
    $tempDir = $expand['Temp']

    $plan = [System.Collections.Generic.List[object]]::new()

    foreach ($command in @($Spec.Resolve)) {
        $commandArguments = @(Expand-WorkerRuntimeList -Values @($command.Arguments) -Context $expand -Pins $Pins)
        # Only the pip command that consumes the constraints file is guarded by it; the
        # separate fixed-version install keeps its own guard folder.
        $commandConstraints = if ($constraintsFile -and ($commandArguments -contains $constraintsFile)) { $constraintsFile } else { '' }
        $plan.Add(@{
                Kind            = 'resolve'
                Exe             = $expand['BuildPython']
                Arguments       = $commandArguments
                DeadlineSeconds = [int]$command.DeadlineSeconds
                LogName         = $command.LogName
                ErrorMessage    = $command.ErrorMessage
                Message         = Expand-WorkerRuntimeTemplate -Value $command.Message -Context $expand -Pins $Pins
                TailLines       = [int]$command.TailLines
                Vendor          = $vendor
                GuardPath       = Join-Path $vendor $Spec.GuardRelative
                ConstraintsFile = $commandConstraints
                StdoutFile      = Join-Path $tempDir ($command.LogName + '.out')
                StderrFile      = Join-Path $tempDir ($command.LogName + '.err')
            })
    }

    if ($Spec.DedupeDistInfos) {
        $plan.Add(@{
                Kind      = 'dedupe'
                VendorDir = $vendor
            })
    }

    # The patch module's apply() verifies its own target snippets and prints what it changed.
    $patchDirectory = Join-Path $expand['Repo'] $Spec.Patch.Directory
    $patchScript = "import sys`nsys.path.insert(0, r'" + $patchDirectory + "')`nimport " +
        $Spec.Patch.Module + "`nprint('\n'.join(" + $Spec.Patch.Module + ".apply(r'" + $vendor + "')))"
    $plan.Add(@{
            Kind            = 'patch'
            Exe             = $expand['BuildPython']
            Arguments       = @('-c', $patchScript)
            DeadlineSeconds = [int]$Spec.Patch.DeadlineSeconds
            LogName         = $Spec.Patch.LogName
            ErrorMessage    = $Spec.Patch.ErrorMessage
            SuccessPrefix   = $Spec.Patch.SuccessPrefix
            StdoutFile      = Join-Path $tempDir ($Spec.Patch.LogName + '.out')
            StderrFile      = Join-Path $tempDir ($Spec.Patch.LogName + '.err')
        })

    $plan.Add(@{
            Kind      = 'scaffold'
            Bundle    = $expand['Bundle']
            RuntimeDir = $runtimeDir
            WorkersDir = $workersDir
            EmbedZip  = Expand-WorkerRuntimeTemplate -Value $Spec.EmbedZip -Context $expand -Pins $Pins
            PthLines  = @(Expand-WorkerRuntimeList -Values @($Spec.PthLines) -Context $expand -Pins $Pins)
            PthPath   = Join-Path $runtimeDir 'python312._pth'
        })

    $plan.Add(@{
            Kind             = 'packages'
            RobocopyName     = $Spec.PackageCopy.RobocopyName
            Source           = $vendor
            RuntimeDir       = $runtimeDir
            Destination      = Join-Path $runtimeDir 'packages'
            ExcludeDirs      = @(Expand-WorkerRuntimeList -Values @($Spec.PackageCopy.ExcludeDirs) -Context $expand -Pins $Pins)
            DeadlineSeconds  = [int]$Spec.PackageCopy.DeadlineSeconds
            RemoveAfterCopy  = @(Expand-WorkerRuntimeList -Values @($Spec.PackageCopy.RemoveAfterCopy) -Context $expand -Pins $Pins)
            WorkingDirectory = $expand['Work']
        })

    $plan.Add(@{
            Kind                    = 'native-dlls'
            RuntimeDir              = $runtimeDir
            PackagesDir             = Join-Path $runtimeDir 'packages'
            RequiredDlls            = @($Spec.NativeDlls)
            OptionalDll             = $Spec.OptionalNativeDll
            MissingDllErrorMessage  = $Spec.MissingNativeDllErrorMessage
        })

    $plan.Add(@{
            Kind           = 'worker-source'
            SourceDir      = Join-Path $expand['Repo'] $Spec.WorkerSource
            SharedProtocol = Join-Path $expand['Repo'] $Spec.SharedProtocol
            WorkersDir     = $workersDir
        })

    $compileFiles = @(Expand-WorkerRuntimeList -Values @($Spec.Compile.Files) -Context $expand -Pins $Pins)
    $fileLines = @(foreach ($file in $compileFiles) { "    r'" + $file + "'," })
    # py_compile without an explicit cfile writes __pycache__/<name>.<tag>.pyc beside each
    # source; for the worker trees that source lives inside the staged bundle, so the shipped
    # tree gained bytecode. The launch flags cannot prevent this: they govern the launched
    # interpreter, not this build-time compile. So the script disables bytecode writing and
    # sends every compiled file to one throwaway path under the run's temp dir.
    $compileCfile = Join-Path $tempDir 'rail-compile.pyc'
    $compileScript = "import sys`nsys.dont_write_bytecode = True`nimport py_compile" +
        "`ncfile = r'" + $compileCfile + "'`nfiles = [`n" + ($fileLines -join "`n") + "`n]" +
        "`nfor f in files:`n    py_compile.compile(f, cfile=cfile, doraise=True)" +
        "`nprint('" + $Spec.Compile.SuccessMessage + "')"
    $plan.Add(@{
            Kind            = 'compile'
            Exe             = $expand['BuildPython']
            Arguments       = @('-c', $compileScript)
            Files           = $compileFiles
            DeadlineSeconds = [int]$Spec.Compile.DeadlineSeconds
            LogName         = $Spec.Compile.LogName
            ErrorMessage    = $Spec.Compile.ErrorMessage
            StdoutFile      = Join-Path $tempDir ($Spec.Compile.LogName + '.out')
            StderrFile      = Join-Path $tempDir ($Spec.Compile.LogName + '.err')
        })

    foreach ($check in @($Spec.PostChecks)) {
        $plan.Add(@{
                Kind            = 'post-check'
                Exe             = Expand-WorkerRuntimeTemplate -Value $check.Exe -Context $expand -Pins $Pins
                Arguments       = @(Expand-WorkerRuntimeList -Values @($check.Arguments) -Context $expand -Pins $Pins)
                DeadlineSeconds = [int]$check.DeadlineSeconds
                LogName         = $check.LogName
                ErrorMessage    = $check.ErrorMessage
                EchoOutput      = [bool]$check.EchoOutput
                StdoutFile      = Join-Path $tempDir ($check.LogName + '.out')
                StderrFile      = Join-Path $tempDir ($check.LogName + '.err')
            })
    }

    $probeRoot = Join-Path $expand['ProbeRoot'] $Spec.Name
    $plan.Add(@{
            Kind             = 'isolation-probe'
            RuntimeDir       = $runtimeDir
            Bundle           = $expand['Bundle']
            ProbeRoot        = $probeRoot
            ProbeScriptFile  = Join-Path $tempDir ('isolation-probe-' + $Spec.Name + '.py')
            StdoutFile       = Join-Path $tempDir ('isolation-probe-' + $Spec.Name + '.out')
            StderrFile       = Join-Path $tempDir ('isolation-probe-' + $Spec.Name + '.err')
            WorkingDirectory = $expand['Repo']
        })

    return @($plan)
}

function Invoke-WorkerRuntimeAssembly {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] [hashtable]$Context,
        [Parameter(Mandatory)] [hashtable]$Pins,
        [switch]$ForceResolve
    )

    $plan = @(Get-WorkerRuntimePlan -Spec $Spec -Context $Context -Pins $Pins)
    $vendor = Expand-WorkerRuntimeTemplate -Value $Spec.VendorDir -Context $Context -Pins $Pins
    $optionalDllFound = $false
    $nativeDlls = @()

    foreach ($step in $plan) {
        switch ($step.Kind) {
            'resolve' {
                $satisfied = $false
                if (-not $ForceResolve) {
                    if ($step.ConstraintsFile) {
                        $satisfied = Test-WorkerRuntimeConstraintsSatisfied -Vendor $step.Vendor -ConstraintsFile $step.ConstraintsFile
                    } elseif (Test-Path -LiteralPath $step.GuardPath) {
                        $satisfied = $true
                    }
                }
                if ($satisfied) {
                    Write-Host "resolve skipped: every pinned package is present in $($step.Vendor)"
                    break
                }
                if ($step.Message) { Write-Host $step.Message }
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                if ($step.TailLines -gt 0) { Get-Content -LiteralPath $step.StdoutFile -Tail $step.TailLines | Write-Host }
            }
            'dedupe' {
                # pip --target can leave two versions of one distribution; the newest dist-info
                # RECORD is the one that describes the tree after the later install overwrote it.
                foreach ($group in @(Get-ChildItem -LiteralPath $step.VendorDir -Directory -Filter '*.dist-info' |
                        Group-Object { ($_.Name -replace '\.dist-info$', '') -replace '-[^-]+$', '' })) {
                    if ($group.Count -gt 1) {
                        $keep = $group.Group | Sort-Object Name | Select-Object -Last 1
                        foreach ($stale in @($group.Group | Where-Object { $_.FullName -ne $keep.FullName })) {
                            Write-Host "removing stale dist-info $($stale.Name) (superseded by $($keep.Name))"
                            Remove-Item $stale.FullName -Recurse -Force
                        }
                    }
                }
            }
            'patch' {
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                Write-Host "$($step.SuccessPrefix)`n$(Get-Content -LiteralPath $step.StdoutFile -Raw)"
            }
            'scaffold' {
                New-Item -ItemType Directory -Force -Path $step.Bundle | Out-Null
                Remove-Item $step.RuntimeDir, $step.WorkersDir -Recurse -Force -ErrorAction SilentlyContinue
                New-Item -ItemType Directory -Force -Path $step.RuntimeDir, $step.WorkersDir | Out-Null
                # Relative ._pth: stdlib zip, local packages, and the worker tree two levels up.
                # No "import site" line, so site is never imported; -I at launch adds the wall.
                Expand-Archive -Force $step.EmbedZip $step.RuntimeDir
                Set-Content -Path $step.PthPath -Value ($step.PthLines -join "`n") -Encoding ASCII
            }
            'packages' {
                $arguments = @($step.Source, $step.Destination, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XD') +
                    @($step.ExcludeDirs)
                Invoke-BuildRobocopy -Name $step.RobocopyName -ArgumentList $arguments `
                    -DeadlineSeconds $step.DeadlineSeconds -WorkingDirectory $step.WorkingDirectory
                foreach ($relative in @($step.RemoveAfterCopy)) {
                    Remove-Item (Join-Path $step.RuntimeDir $relative) -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            'native-dlls' {
                foreach ($dll in @($step.RequiredDlls)) {
                    if (-not (Test-Path (Join-Path $step.RuntimeDir $dll))) {
                        throw "$($step.MissingDllErrorMessage) $dll."
                    }
                }
                # Native extension wheels need the C++ runtime beside python.exe; ship it when
                # any vendored wheel carries it.
                $optional = Get-ChildItem -Path $step.PackagesDir -Filter $step.OptionalDll -Recurse `
                    -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($optional -and -not (Test-Path (Join-Path $step.RuntimeDir $step.OptionalDll))) {
                    Copy-Item $optional.FullName (Join-Path $step.RuntimeDir $step.OptionalDll)
                }
                $optionalDllFound = [bool]$optional
                $nativeDlls = @($step.RequiredDlls) + $(if ($optional) { @($step.OptionalDll) } else { @() })
            }
            'worker-source' {
                Copy-Item (Join-Path $step.SourceDir '*.py') $step.WorkersDir
                Copy-Item $step.SharedProtocol $step.WorkersDir
            }
            'compile' {
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                Write-Host (Get-Content -LiteralPath $step.StdoutFile -Raw)
            }
            'post-check' {
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                if ($step.EchoOutput) { Write-Host (Get-Content -LiteralPath $step.StdoutFile -Raw) }
            }
            'isolation-probe' {
                # Strict, hostile, contained: the shipped interpreter must boot without site,
                # refuse a user-site sentinel where the Windows user site would live (APPDATA
                # redirected into the probe root), refuse a PYTHONPATH module, and resolve only
                # bundle-owned sys.path entries.
                Remove-Item $step.ProbeRoot -Recurse -Force -ErrorAction SilentlyContinue
                New-Item -ItemType Directory -Force -Path (Join-Path $step.ProbeRoot 'Python/Python312/site-packages'), (Join-Path $step.ProbeRoot 'pythonpath-hostile') | Out-Null
                Set-Content -Path (Join-Path $step.ProbeRoot 'Python/Python312/site-packages/sentinel.py') -Value "raise SystemExit('ambient user-site sentinel was imported')" -Encoding ASCII
                Set-Content -Path (Join-Path $step.ProbeRoot 'pythonpath-hostile/hostile_mod.py') -Value "raise SystemExit('PYTHONPATH sentinel was imported')" -Encoding ASCII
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
                Set-Content -Path $step.ProbeScriptFile -Value $probeSource -Encoding UTF8
                $savedAppData = $env:APPDATA
                $savedPythonPath = $env:PYTHONPATH
                try {
                    $env:APPDATA = $step.ProbeRoot
                    $env:PYTHONPATH = Join-Path $step.ProbeRoot 'pythonpath-hostile'
                    $probe = Invoke-TreeProcess -FilePath (Join-Path $step.RuntimeDir 'python.exe') `
                        -ArgumentList @('-B', '-I', $step.ProbeScriptFile) `
                        -WorkingDirectory $step.WorkingDirectory -DeadlineSeconds 300 `
                        -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                } finally {
                    $env:APPDATA = $savedAppData
                    $env:PYTHONPATH = $savedPythonPath
                }
                if ($probe.ExitCode -ne 0) { throw "runtime isolation probe failed (exit $($probe.ExitCode)): $($probe.StdErr)" }
                $probeInfo = Get-Content -LiteralPath $step.StdoutFile -Raw | ConvertFrom-Json
                if (-not $probeInfo.isolated) { throw 'runtime isolation probe: sys.flags.isolated is false; the interpreter is not isolated.' }
                if ($probeInfo.site_imported) { throw 'runtime isolation probe: site was imported; ambient site resolution is active.' }
                if ($probeInfo.sentinel -ne 'blocked') { throw "runtime isolation probe: the user-site sentinel was $($probeInfo.sentinel)." }
                if ($probeInfo.hostile_mod -ne 'blocked') { throw "runtime isolation probe: the PYTHONPATH module was $($probeInfo.hostile_mod)." }
                $bundleRoot = (Get-Item $step.Bundle).FullName.TrimEnd('\')
                foreach ($entry in @($probeInfo.path)) {
                    if ($entry) {
                        $resolved = (Resolve-Path -LiteralPath $entry -ErrorAction SilentlyContinue)
                        $full = if ($resolved) { $resolved.Path } else { $entry }
                        $normalized = $full.TrimEnd('\')
                        $owned = $normalized -eq $bundleRoot -or
                            $normalized.StartsWith($bundleRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)
                        if (-not $owned) { throw "runtime isolation probe: sys.path carries a non-bundle location: $entry" }
                    }
                }
                Write-Host "runtime isolation ($($Spec.Name)): site not imported, user-site and PYTHONPATH sentinels blocked, sys.path bundle-owned."
            }
        }
    }

    $scaffold = $plan | Where-Object { $_.Kind -eq 'scaffold' } | Select-Object -First 1
    return [pscustomobject]@{
        Name             = $Spec.Name
        VendorDir        = $vendor
        RuntimeDir       = $Context.Runtime
        WorkersDir       = $Context.Workers
        PthLines         = @($scaffold.PthLines)
        DistInfos        = @(Get-ChildItem -LiteralPath $vendor -Directory -Filter '*.dist-info' | Sort-Object Name)
        PatchTargets     = @($Spec.Patch.Targets)
        NativeDlls       = @($nativeDlls)
        OptionalDllFound = $optionalDllFound
    }
}

function Add-WorkerManifestPin {
    param(
        $ManifestPins,
        [string]$Path,
        [string]$File,
        [string]$What
    )

    $item = Get-Item -LiteralPath $File
    $ManifestPins.Add([ordered]@{
            path   = $Path
            bytes  = $item.Length
            sha256 = Get-BuildSha256 $File
            what   = $What
        })
}

function Add-WorkerRuntimeManifestPins {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] $Runtime,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] $PatchEntry,
        [Parameter(Mandatory)] $ManifestPins,
        [Parameter(Mandatory)] [hashtable]$Pins
    )

    $runtimeRoot = "runtime/$($Spec.Name)"
    $labels = $Spec.Manifest.Labels

    $section = [ordered]@{}
    foreach ($key in $Spec.Manifest.StaticFields.Keys) {
        $section[$key] = Expand-WorkerRuntimeTemplate -Value ([string]$Spec.Manifest.StaticFields[$key]) `
            -Context @{} -Pins $Pins
    }
    $section['pth'] = @($Runtime.PthLines)
    $section['pythonExePath'] = "$runtimeRoot/python.exe"
    $section['pythonExeSha256'] = Get-BuildSha256 (Join-Path $Runtime.RuntimeDir 'python.exe')
    $section['pythonExeBytes'] = (Get-Item -LiteralPath (Join-Path $Runtime.RuntimeDir 'python.exe')).Length
    $section['pthPath'] = "$runtimeRoot/python312._pth"
    $Manifest[$Spec.Manifest.SectionName] = $section

    Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/python.exe" `
        -File (Join-Path $Runtime.RuntimeDir 'python.exe') -What $labels.PythonExe
    Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/python312._pth" `
        -File (Join-Path $Runtime.RuntimeDir 'python312._pth') -What $labels.Pth
    foreach ($dll in @($Runtime.NativeDlls)) {
        Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/$dll" `
            -File (Join-Path $Runtime.RuntimeDir $dll) -What ($labels.NativeDll -f $dll)
    }

    # One map entry per dist-info directory name: two versions of one distribution coexist
    # (e.g. setuptools), and a distribution-name key would drop all but the last version.
    $packages = [ordered]@{}
    foreach ($distInfo in @($Runtime.DistInfos)) {
        if (@($labels.RecordSkip) -contains $distInfo.Name) { continue }
        $record = Join-Path $distInfo.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $record)) { throw ($labels.MissingRecordError -f $distInfo.Name) }
        $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
        $distribution = $parts[0..($parts.Count - 2)] -join '-'
        $version = $parts[-1]
        $packages[$distInfo.Name] = [ordered]@{
            distribution = $distribution
            version      = $version
            path         = "$runtimeRoot/packages/$($distInfo.Name)"
            recordSha256 = Get-BuildSha256 $record
            recordBytes  = (Get-Item -LiteralPath $record).Length
        }
        Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/packages/$($distInfo.Name)/RECORD" `
            -File $record -What ($labels.PackageRecord -f $distribution, $version)
    }
    $Manifest[$Spec.Manifest.PackagesKey] = $packages

    foreach ($target in @($Runtime.PatchTargets)) {
        $source = Join-Path $Runtime.VendorDir $target
        if (-not (Test-Path -LiteralPath $source)) { throw ($labels.MissingTargetError -f $target) }
        $PatchEntry['targets'] += [ordered]@{
            path   = "$runtimeRoot/packages/$($target -replace '\\', '/')"
            sha256 = Get-BuildSha256 $source
            bytes  = (Get-Item -LiteralPath $source).Length
        }
        Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/packages/$target" `
            -File $source -What ($labels.PatchedFile -f $target)
    }
}

# A compile step writes .pyc files, and for the worker trees the sources sit inside the staged
# bundle: py_compile's default cfile would ship __pycache__ to every user. Bytecode suppression
# is therefore a property of the plan, checked on every plan the self-test can make, including
# one from a spec the shipped table may not contain yet.
function Assert-WorkerRuntimeCompilePurity {
    param(
        [hashtable]$Spec,
        [object[]]$Plan,
        [string]$Label,
        [string]$PlanText
    )

    $steps = @($Plan | Where-Object { $_.Kind -eq 'compile' })
    if ($steps.Count -ne 1) {
        throw "worker runtime rail self-test: the plan for '$Label' carries $($steps.Count) compile steps, expected 1."
    }
    $step = $steps[0]
    $compileText = [string]@($step.Arguments)[1]
    # Split so this check's own source text never reads as the leaking call it forbids. It runs
    # first because it is the sharper signal: the pre-fix line also lacks the tokens below, and
    # the leak is the defect worth naming.
    $leaking = 'py_compile.compile(f, ' + 'doraise=True)'
    if ($compileText.Contains($leaking)) {
        throw "worker runtime rail self-test: the compile step for '$Label' still writes __pycache__ beside each source."
    }
    foreach ($required in @('dont_write_bytecode', 'cfile=')) {
        if (-not $compileText.Contains($required)) {
            throw "worker runtime rail self-test: the compile step for '$Label' does not carry '$required'; bytecode would land beside the sources."
        }
    }
    foreach ($file in @($step.Files)) {
        if (-not $PlanText.Contains(([string]$file).Replace('\', '\\'))) {
            throw "worker runtime rail self-test: the plan for '$Label' does not carry the compile file '$file'."
        }
    }
    if (-not $PlanText.Contains([string]$Spec.Compile.SuccessMessage)) {
        throw "worker runtime rail self-test: the plan for '$Label' does not carry the compile success message."
    }
}

# Fails unless every required kind appears in the plan, in the required order, with other
# kinds allowed between them.
function Assert-WorkerRuntimeKinds {
    param(
        [string[]]$Kinds,
        [string[]]$Required,
        [string]$Label
    )
    $index = 0
    foreach ($kind in $Kinds) {
        if ($index -lt $Required.Count -and $kind -eq $Required[$index]) { $index++ }
    }
    if ($index -ne $Required.Count) {
        throw "worker runtime rail self-test: the plan for '$Label' is missing '$($Required[$index])' in order (kinds: $($Kinds -join ', '))."
    }
}

function Invoke-WorkerRuntimeRailSelfTest {
    $railPath = $script:WorkerRuntimeRailSource
    if (-not $railPath -or -not (Test-Path -LiteralPath $railPath -PathType Leaf)) {
        throw 'worker runtime rail self-test: the rail source path is unknown.'
    }

    $specs = @(Get-WorkerRuntimeSpecs)
    if ($specs.Count -ne 2) {
        throw "worker runtime rail self-test: expected exactly 2 runtime specs, found $($specs.Count)."
    }
    $names = @($specs | ForEach-Object { $_.Name })
    if (@($names | Sort-Object -Unique).Count -ne 2) {
        throw 'worker runtime rail self-test: the spec names are not distinct.'
    }
    $vendorTemplates = @($specs | ForEach-Object { $_.VendorDir })
    if (@($vendorTemplates | Sort-Object -Unique).Count -ne 2) {
        throw 'worker runtime rail self-test: the spec vendor directories are not distinct.'
    }

    $pins = @{}
    foreach ($pin in @(
            @{ name = 'python-3.12.10-embed-amd64.zip'; sha256 = ('a' * 64) }
            @{ name = 'get-pip.py'; sha256 = ('b' * 64) }
            @{ name = 'third-wheel.whl'; sha256 = ('c' * 64) }
        )) { $pins[$pin.name] = $pin }

    $baseContext = @{
        Repo            = 'C:\rail-selftest\repo'
        Work            = 'C:\rail-selftest\work'
        Downloads       = 'C:\rail-selftest\downloads'
        Temp            = 'C:\rail-selftest\temp'
        CacheVendor     = 'C:\rail-selftest\cache\vendor'
        Bundle          = 'C:\rail-selftest\bundle'
        ProbeRoot       = 'C:\rail-selftest\probe'
        BuildPython     = 'C:\rail-selftest\cache\python\build\python.exe'
        Runtime         = 'C:\rail-selftest\bundle\runtime\first'
        Workers         = 'C:\rail-selftest\bundle\workers\first'
    }

    # The specs' vendor templates name their own cache keys; supply each key here without
    # restating it, so the same spec data drives the self-test and the real bundle.
    foreach ($spec in $specs) {
        foreach ($match in [regex]::Matches($spec.VendorDir, '\{\{(?<key>[A-Za-z][A-Za-z0-9]*)\}\}')) {
            $key = $match.Groups['key'].Value
            if (-not $baseContext.ContainsKey($key)) {
                $baseContext[$key] = Join-Path 'C:\rail-selftest\cache' $key.ToLowerInvariant()
            }
        }
    }

    $requiredKinds = @('resolve', 'patch', 'scaffold', 'packages', 'native-dlls', 'worker-source', 'compile', 'isolation-probe')
    foreach ($spec in $specs) {
        $context = $baseContext.Clone()
        $context.Runtime = Join-Path $baseContext.Bundle ("runtime/" + $spec.Name)
        $context.Workers = Join-Path $baseContext.Bundle ("workers/" + $spec.Name)
        $plan = @(Get-WorkerRuntimePlan -Spec $spec -Context $context -Pins $pins)
        $kinds = @($plan | ForEach-Object { $_.Kind })
        Assert-WorkerRuntimeKinds -Kinds $kinds -Required $requiredKinds -Label $spec.Name
        $planText = $plan | ConvertTo-Json -Depth 8 -Compress
        # JSON escapes the separators, so match the escaped form of the expected path.
        $runtimeNeedle = $context.Runtime.Replace('\', '\\')
        $workersNeedle = $context.Workers.Replace('\', '\\')
        if (-not $planText.Contains($runtimeNeedle) -or -not $planText.Contains($workersNeedle)) {
            throw "worker runtime rail self-test: the plan for '$($spec.Name)' does not carry the per-runtime paths."
        }
        Assert-WorkerRuntimeCompilePurity -Spec $spec -Plan $plan -Label $spec.Name -PlanText $planText
    }

    # The purity rule must catch a regression, not just describe one: a plan built from the
    # leaking call shape has to be rejected, or the assertion above proves nothing. The needle
    # is assembled from fragments so this file carries no copy of the call it forbids.
    $leakingCall = 'py_compile.compile(f, ' + 'doraise=True)'
    $fixtureSpec = @{
        Compile = @{
            Files          = @("C:\rail-selftest\bundle\workers\first\worker.py")
            SuccessMessage = 'leaking fixture compiles'
        }
    }
    $fixturePlan = @(@{
            Kind      = 'compile'
            Files     = @("C:\rail-selftest\bundle\workers\first\worker.py")
            Arguments = @('-c', ('import sys' + "`n" + 'sys.dont_write_bytecode = True' + "`n" +
                    'cfile = r' + "'" + "C:\rail-selftest\temp\rail-compile.pyc" + "'" + "`n" +
                    'for f in files:' + "`n    " + $leakingCall))
        })
    try {
        Assert-WorkerRuntimeCompilePurity -Spec $fixtureSpec -Plan $fixturePlan -Label 'leaking fixture' `
            -PlanText ($fixturePlan | ConvertTo-Json -Depth 6 -Compress)
        throw 'worker runtime rail self-test: a compile step that still writes beside each source was accepted.'
    } catch {
        if (-not $_.Exception.Message.Contains('still writes __pycache__')) { throw }
    }
    # Suppression is two independent tokens; either one alone must be rejected. A script with
    # the flag but no cfile still leaves py_compile's default path in charge — the exact defect
    # this rule exists for — while a cfile without the flag still lets imports write caches.
    $halfPlans = @(
        @{
            Label    = 'flag-only fixture'
            Text     = ('import sys' + "`n" + 'sys.dont_write_bytecode = True' + "`n" +
                'for f in files:' + "`n    py_compile.compile(f, doraise=True)`n")
            Expected = 'still writes __pycache__'
        }
        @{
            Label    = 'cfile-only fixture'
            Text     = ('import py_compile' + "`n" + 'cfile = r' + "'" + 'C:\rail-selftest\temp\rail-compile.pyc' + "'" + "`n" +
                'for f in files:' + "`n    py_compile.compile(f, cfile=cfile, doraise=True)`n")
            Expected = 'dont_write_bytecode'
        }
    )
    foreach ($half in $halfPlans) {
        $plan = @(@{
                Kind      = 'compile'
                Files     = @("C:\rail-selftest\bundle\workers\first\worker.py")
                Arguments = @('-c', $half.Text)
            })
        try {
            Assert-WorkerRuntimeCompilePurity -Spec $fixtureSpec -Plan $plan -Label $half.Label `
                -PlanText ($plan | ConvertTo-Json -Depth 6 -Compress)
            throw "worker runtime rail self-test: the $($half.Label) compile step was accepted."
        } catch {
            if (-not $_.Exception.Message.Contains($half.Expected)) { throw }
        }
    }

    # Constraint guard: the resolve step is skipped only when every pinned package exists in
    # the vendor tree at that exact version; a missing package or a wrong version resolves.
    $guardRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('rail-guard-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $guardRoot | Out-Null
    try {
        $guardFile = Join-Path $guardRoot 'constraints.txt'
        Set-Content -LiteralPath $guardFile -Value "alpha==1.0`n# a comment`n`nbeta==2.0" -Encoding ASCII
        if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $guardRoot -ConstraintsFile $guardFile) {
            throw 'worker runtime rail self-test: an empty vendor tree satisfied the constraints.'
        }
        New-Item -ItemType Directory -Force -Path (Join-Path $guardRoot 'alpha-1.0.dist-info') | Out-Null
        if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $guardRoot -ConstraintsFile $guardFile) {
            throw 'worker runtime rail self-test: a missing pinned package satisfied the constraints.'
        }
        New-Item -ItemType Directory -Force -Path (Join-Path $guardRoot 'beta-2.0.dist-info') | Out-Null
        if (-not (Test-WorkerRuntimeConstraintsSatisfied -Vendor $guardRoot -ConstraintsFile $guardFile)) {
            throw 'worker runtime rail self-test: a complete pinned set was rejected.'
        }
        Set-Content -LiteralPath $guardFile -Value 'alpha==1.1' -Encoding ASCII
        if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $guardRoot -ConstraintsFile $guardFile) {
            throw 'worker runtime rail self-test: a wrong pinned version satisfied the constraints.'
        }
        Move-Item -LiteralPath $guardFile -Destination (Join-Path $guardRoot 'constraints.moved')
        if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $guardRoot -ConstraintsFile $guardFile) {
            throw 'worker runtime rail self-test: a missing constraints file satisfied the constraints.'
        }
    } finally {
        Remove-Item -LiteralPath $guardRoot -Recurse -Force -ErrorAction SilentlyContinue
    }

    # The third-runtime proof: a synthetic spec with fresh values produces the same complete
    # plan shape and its own paths, so a new runtime needs a spec entry, not assembly code.
    $synthetic = @{
        Name                         = 'third'
        VendorDir                    = 'C:\rail-selftest\cache\vendor-other'
        WorkerSource                 = 'workers/shared'
        SharedProtocol               = 'workers/shared/protocol.py'
        GuardRelative                = 'third_pkg'
        EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
        PthLines                     = @('python312.zip', '.', 'third-packages', '../../workers/third')
        Resolve                      = @(
            @{
                Arguments       = @('-m', 'pip', 'install', '--target', '{{Vendor}}', 'third==1.0')
                DeadlineSeconds = 5
                LogName         = 'pip-third'
                ErrorMessage    = 'third resolution failed'
                Message         = 'resolving third packages into {{Vendor}}'
                TailLines       = 1
            }
        )
        DedupeDistInfos              = $true
        PackageCopy                  = @{
            RobocopyName    = 'third-packages'
            ExcludeDirs     = @('__pycache__')
            DeadlineSeconds = 5
            RemoveAfterCopy = @()
        }
        Patch                        = @{
            Directory       = 'build/patches/third'
            Module          = 'third_patch'
            Source          = 'build/patches/third/third_patch.py'
            Targets         = @('third_pkg/one.py')
            DeadlineSeconds = 5
            LogName         = 'patch-third'
            ErrorMessage    = 'third patch failed'
            SuccessPrefix   = 'applied third patches:'
        }
        Compile                      = @{
            Files           = @('{{Vendor}}/third_pkg/one.py')
            DeadlineSeconds = 5
            LogName         = 'compile-third'
            ErrorMessage    = 'third files do not compile'
            SuccessMessage  = 'third patched tree compiles: 1 files'
        }
        PostChecks                   = @(
            @{
                Exe             = '{{Runtime}}/python.exe'
                Arguments       = @('-I', '{{Workers}}/worker.py', '--self-check')
                DeadlineSeconds = 5
                LogName         = 'third-self-check'
                ErrorMessage    = 'third self-check failed'
                EchoOutput      = $true
            }
        )
        NativeDlls                   = @('vcruntime140.dll')
        OptionalNativeDll            = 'msvcp140.dll'
        MissingNativeDllErrorMessage = 'third runtime is missing'
        Manifest                     = @{
            SectionName  = 'third'
            PackagesKey  = 'thirdPackages'
            StaticFields = [ordered]@{
                provider = 'third'
                sha256   = '{{Pin:third-wheel.whl}}'
            }
            Labels       = @{
                PythonExe          = 'third python.exe'
                Pth                = 'third ._pth'
                NativeDll          = 'third native DLL {0}'
                PackageRecord      = 'third package RECORD: {0} {1}'
                PatchedFile        = 'third patched file {0}'
                RecordSkip         = @()
                MissingRecordError = 'third distribution {0} has no RECORD.'
                MissingTargetError = 'third target missing from the tree: {0}'
            }
        }
    }
    $syntheticContext = $baseContext.Clone()
    $syntheticContext.Runtime = Join-Path $baseContext.Bundle 'runtime/third'
    $syntheticContext.Workers = Join-Path $baseContext.Bundle 'workers/third'
    $syntheticPlan = @(Get-WorkerRuntimePlan -Spec $synthetic -Context $syntheticContext -Pins $pins)
    $expectedKinds = @('resolve', 'dedupe', 'patch', 'scaffold', 'packages', 'native-dlls', 'worker-source', 'compile', 'post-check', 'isolation-probe')
    $actualKinds = @($syntheticPlan | ForEach-Object { $_.Kind })
    if (($actualKinds -join ',') -ne ($expectedKinds -join ',')) {
        throw "worker runtime rail self-test: the synthetic spec plan is '$($actualKinds -join ', ')', expected '$($expectedKinds -join ', ')'."
    }
    $syntheticText = $syntheticPlan | ConvertTo-Json -Depth 8 -Compress
    foreach ($needle in @($syntheticContext.Runtime.Replace('\', '\\'), $syntheticContext.Workers.Replace('\', '\\'),
            'third_patch', 'third patched tree compiles: 1 files')) {
        if (-not $syntheticText.Contains($needle)) {
            throw "worker runtime rail self-test: the synthetic plan does not carry '$needle'."
        }
    }
    # A new runtime must inherit the bytecode rule from the rail, not restate it in its spec.
    Assert-WorkerRuntimeCompilePurity -Spec $synthetic -Plan $syntheticPlan -Label 'third' -PlanText $syntheticText

    # The source scan proves the claim no review can prove by eye: the rail file names no
    # runtime. Fragments keep the scan itself from tripping the scan.
    $forbidden = @(('book' + 'nlp'), ('e' + 'dge'))
    $railText = Get-Content -LiteralPath $railPath -Raw
    foreach ($word in $forbidden) {
        if ($railText.IndexOf($word, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            throw "worker runtime rail self-test: the rail source names '$word'; runtime differences belong in the spec records."
        }
    }

    Write-Host ('worker runtime rail self-test passed: 2 specs, synthetic third spec plan complete, ' +
        'compile steps bytecode-free (3 plans + 2 rejection proofs), no runtime names in the rail.')
}
