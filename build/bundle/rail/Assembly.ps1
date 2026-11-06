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

    # A resolve writes every command of a runtime or none: a subset resolved into the empty
    # scratch tree would swap in an incomplete vendor tree. So every guard is evaluated once
    # here; ForceResolve resolves the whole set, and a satisfied set writes nothing.
    $resolveRuns = $ForceResolve.IsPresent
    if (-not $resolveRuns) {
        foreach ($step in @($plan | Where-Object { $_.Kind -eq 'resolve' })) {
            $satisfied = if ($step.ConstraintsFile) {
                Test-WorkerRuntimeConstraintsSatisfied -Vendor $step.Vendor -ConstraintsFile $step.ConstraintsFile
            } else {
                Test-Path -LiteralPath $step.GuardPath
            }
            if (-not $satisfied) {
                $resolveRuns = $true
                break
            }
            # A tree resolved before the launcher strip existed satisfies every version pin and
            # still hashes differently on each machine, so the strip's postcondition is a guard.
            if ($step.Vendor -and -not (Test-VendoredConsoleScriptsAbsent -PackagesRoot $step.Vendor)) {
                Write-Host "re-resolving: $($step.Vendor) still holds pip console-script launchers"
                $resolveRuns = $true
                break
            }
        }
    }
    $scratchVendor = Join-Path $Context.ScratchVendor $Spec.Name
    if ($resolveRuns) {
        # A resolve starts from an empty tree, so a tree from an earlier resolve can never keep
        # distributions that the current pins no longer name.
        Remove-Item -LiteralPath $scratchVendor -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $scratchVendor | Out-Null
    }

    foreach ($step in $plan) {
        switch ($step.Kind) {
            'resolve' {
                if (-not $resolveRuns) {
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
                if (-not $resolveRuns) { break }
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
                if (-not $resolveRuns) { break }
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                Write-Host "$($step.SuccessPrefix)`n$(Get-Content -LiteralPath $step.StdoutFile -Raw)"
            }
            'strip-console-scripts' {
                if (-not $resolveRuns) { break }
                $dropped = Remove-VendoredConsoleScripts -PackagesRoot $step.Vendor
                Write-Host "$($step.SuccessPrefix) $dropped RECORD rows, bin tree removed"
            }
            'vendor-swap' {
                if (-not $resolveRuns) { break }
                Move-BuildVendorTree -Source $step.Source -Destination $step.Destination `
                    -Invalidate @($step.Invalidate)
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
                New-BuildHardLinkTree -Source $step.Source -Destination $step.Destination `
                    -ExcludeDirs @($step.ExcludeDirs)
                foreach ($relative in @($step.RemoveAfterCopy)) {
                    Remove-Item (Join-Path $step.RuntimeDir $relative) -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            'cuda-dlls' {
                foreach ($name in @($step.Names)) {
                    $source = Join-Path $step.SourceDir $name
                    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                        throw "CUDA runtime DLL '$name' is absent from '$($step.SourceDir)'; the source runtime must stage it first."
                    }
                    New-BuildHardLink -Source $source -Destination (Join-Path $step.DestinationDir $name)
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
                foreach ($dataFile in @($step.DataFiles)) {
                    Copy-Item (Join-Path $step.SourceDir $dataFile) $step.WorkersDir
                }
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
    $patchTargets = if ($Spec.ContainsKey('Patch') -and $Spec.Patch) { @($Spec.Patch.Targets) } else { @() }
    return [pscustomobject]@{
        Name             = $Spec.Name
        VendorDir        = $vendor
        RuntimeDir       = $Context.Runtime
        WorkersDir       = $Context.Workers
        PthLines         = @($scaffold.PthLines)
        DistInfos        = @(Get-ChildItem -LiteralPath $vendor -Directory -Filter '*.dist-info' | Sort-Object Name)
        PatchTargets     = $patchTargets
        NativeDlls       = @($nativeDlls)
        OptionalDllFound = $optionalDllFound
    }
}
