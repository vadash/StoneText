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

    Invoke-WorkerRuntimeRailSelfTest plans every shipped spec and requires exactly one
    bytecode-free compile step, refuses a compile script that leaks __pycache__ or half of the
    suppression contract, and proves the resolve guard re-resolves an incomplete vendor tree.
#>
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
# is therefore a property of the plan, checked on every plan the self-test makes.
function Assert-WorkerRuntimeCompilePurity {
    param(
        [object[]]$Plan,
        [string]$Label
    )

    $steps = @($Plan | Where-Object { $_.Kind -eq 'compile' })
    if ($steps.Count -ne 1) {
        throw "worker runtime rail self-test: the plan for '$Label' carries $($steps.Count) compile steps, expected 1."
    }
    $compileText = [string]@($steps[0].Arguments)[1]
    # Split so this check's own source text never reads as the leaking call it forbids; it runs
    # first because it is the sharper signal.
    $leaking = 'py_compile.compile(f, ' + 'doraise=True)'
    if ($compileText.Contains($leaking)) {
        throw "worker runtime rail self-test: the compile step for '$Label' still writes __pycache__ beside each source."
    }
    foreach ($required in @('dont_write_bytecode', 'cfile=')) {
        if (-not $compileText.Contains($required)) {
            throw "worker runtime rail self-test: the compile step for '$Label' does not carry '$required'; bytecode would land beside the sources."
        }
    }
}

function Invoke-WorkerRuntimeRailSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $specs = @(Get-WorkerRuntimeSpecs)
    if ($specs.Count -lt 1) { throw 'worker runtime rail self-test: the spec records are empty.' }
    $pins = @{}
    foreach ($pin in @(
            @{ name = 'python-3.12.10-embed-amd64.zip'; sha256 = ('a' * 64) }
            @{ name = 'get-pip.py'; sha256 = ('b' * 64) }
        )) { $pins[$pin.name] = $pin }
    $context = @{
        Repo        = 'C:\rail-selftest\repo'
        Work        = 'C:\rail-selftest\work'
        Downloads   = 'C:\rail-selftest\downloads'
        Temp        = 'C:\rail-selftest\temp'
        CacheVendor = 'C:\rail-selftest\cache\vendor'
        Bundle      = 'C:\rail-selftest\bundle'
        ProbeRoot   = 'C:\rail-selftest\probe'
        BuildPython = 'C:\rail-selftest\cache\python\build\python.exe'
    }
    # The specs name their own cache keys in the vendor template; supply each key here rather
    # than restating it, so the same spec data drives the self-test and the real bundle.
    foreach ($spec in $specs) {
        foreach ($match in [regex]::Matches($spec.VendorDir, '\{\{(?<key>[A-Za-z][A-Za-z0-9]*)\}\}')) {
            $key = $match.Groups['key'].Value
            if (-not $context.ContainsKey($key)) { $context[$key] = "C:\rail-selftest\cache\$($key.ToLowerInvariant())" }
        }
    }
    # Acceptance: every shipped spec yields exactly one bytecode-free compile step.
    foreach ($spec in $specs) {
        $specContext = $context.Clone()
        $specContext.Runtime = Join-Path $context.Bundle "runtime/$($spec.Name)"
        $specContext.Workers = Join-Path $context.Bundle "workers/$($spec.Name)"
        $plan = @(Get-WorkerRuntimePlan -Spec $spec -Context $specContext -Pins $pins)
        Assert-WorkerRuntimeCompilePurity -Plan $plan -Label $spec.Name
    }
    # The purity rule must refuse a regression, or acceptance proves nothing; the leaking call is
    # assembled from fragments so this file never contains it.
    $leaking = 'py_compile.compile(f, ' + 'doraise=True)'
    $cfile = "cfile = r'C:\rail-selftest\temp\rail-compile.pyc'"
    $cases = @(
        @{ label = 'a compile script that writes beside each source'; needle = 'still writes __pycache__'
            text = 'for f in files:' + "`n    " + $leaking }
        @{ label = 'dont_write_bytecode without cfile='; needle = 'cfile='
            text = 'sys.dont_write_bytecode = True' + "`nfor f in files:" + "`n    py_compile.compile(f, optimize=0, doraise=True)" }
        @{ label = 'cfile= without dont_write_bytecode'; needle = 'dont_write_bytecode'
            text = $cfile + "`nfor f in files:" + "`n    py_compile.compile(f, cfile=cfile, doraise=True)" }
    )
    foreach ($case in $cases) {
        $message = ''
        try {
            Assert-WorkerRuntimeCompilePurity -Label $case.label `
                -Plan @(@{ Kind = 'compile'; Arguments = @('-c', $case.text) })
        } catch { $message = [string]$_.Exception.Message }
        if (-not $message.Contains($case.needle)) {
            throw "worker runtime rail self-test: $($case.label) was not refused for '$($case.needle)': $message"
        }
    }
    # The resolve step is skipped only when every pinned package is vendored at that exact
    # version; anything less resolves again.
    $guard = Join-Path $TempDir 'rail-constraints'
    if (Test-Path -LiteralPath $guard) { Remove-Item -LiteralPath $guard -Recurse -Force }
    $vendor = Join-Path $guard 'vendor'
    New-Item -ItemType Directory -Force -Path $vendor | Out-Null
    $constraints = Join-Path $guard 'constraints.txt'
    Set-Content -LiteralPath $constraints -Value "alpha==1.0`n# a comment`n`nbeta==2.0" -Encoding ASCII
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: an empty vendor tree satisfied the constraints.'
    }
    New-Item -ItemType Directory -Force -Path "$vendor/alpha-1.0.dist-info" | Out-Null
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: a missing pinned package satisfied the constraints.'
    }
    New-Item -ItemType Directory -Force -Path "$vendor/beta-2.0.dist-info" | Out-Null
    if (-not (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints)) {
        throw 'worker runtime rail self-test: a complete pinned set was refused.'
    }
    Set-Content -LiteralPath $constraints -Value 'alpha==1.1' -Encoding ASCII
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: a wrong pinned version satisfied the constraints.'
    }
    Write-Host 'worker runtime rail self-test passed: one bytecode-free compile step per spec, 3 compile-script refusals, constraints guard.'
}
