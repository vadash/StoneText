function Get-WorkerRuntimePlan {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] [hashtable]$Context
    )

    $expand = @{}
    foreach ($key in $Context.Keys) { $expand[$key] = [string]$Context[$key] }
    $stageRoot = Join-Path $Context.Temp 'runtime-stage'
    $scratchRuntime = Join-Path $stageRoot $Spec.Name
    $scratchWorkers = Join-Path (Join-Path $stageRoot 'workers') $Spec.Name
    $scratchVendor = Join-Path $scratchRuntime 'packages'
    $expand['ScratchRuntime'] = $scratchRuntime
    $expand['ScratchVendor'] = $scratchVendor
    if ($Spec.ContainsKey('Constraints') -and $Spec.Constraints) {
        $expand['ConstraintsFile'] = Join-Path $expand['Repo'] ([string]$Spec.Constraints)
    }
    $runtimeDir = $expand['Runtime']
    $workersDir = $expand['Workers']
    $tempDir = $expand['Temp']
    $packagesOnly = $Spec.ContainsKey('PackagesOnly') -and [bool]$Spec.PackagesOnly

    $plan = [System.Collections.Generic.List[object]]::new()

    # Scaffold first, directly in the scratch runtime: the embeddable interpreter and its ._pth
    # for a full runtime, or the empty packages root for a packages-only shared unit.
    if ($packagesOnly) {
        $plan.Add(@{
                Kind         = 'scaffold'
                PackagesOnly = $true
                RuntimeDir   = $scratchRuntime
            })
    } else {
        $plan.Add(@{
                Kind         = 'scaffold'
                PackagesOnly = $false
                RuntimeDir   = $scratchRuntime
                EmbedZip     = Expand-WorkerRuntimeTemplate -Value $Spec.EmbedZip -Context $expand
                PthLines     = @(Expand-WorkerRuntimeList -Values @($Spec.PthLines) -Context $expand)
                PthPath      = Join-Path $scratchRuntime 'python312._pth'
            })
    }

    foreach ($command in @($Spec.Resolve)) {
        $plan.Add(@{
                Kind            = 'resolve'
                Exe             = $expand['BuildPython']
                Arguments       = @(Expand-WorkerRuntimeList -Values @($command.Arguments) -Context $expand)
                DeadlineSeconds = [int]$command.DeadlineSeconds
                LogName         = $command.LogName
                ErrorMessage    = $command.ErrorMessage
                Message         = Expand-WorkerRuntimeTemplate -Value $command.Message -Context $expand
                TailLines       = [int]$command.TailLines
                StdoutFile      = Join-Path $tempDir ($command.LogName + '.out')
                StderrFile      = Join-Path $tempDir ($command.LogName + '.err')
            })
    }

    if ($Spec.DedupeDistInfos) {
        $plan.Add(@{
                Kind      = 'dedupe'
                VendorDir = $scratchVendor
            })
    }

    # The patch module's apply() verifies its own target snippets and prints what it changed.
    # A runtime that ships upstream bytes unchanged declares no Patch and gets no step.
    if ($Spec.ContainsKey('Patch') -and $Spec.Patch) {
        $patchDirectory = Join-Path $expand['Repo'] $Spec.Patch.Directory
        $patchScript = "import sys`nsys.path.insert(0, r'" + $patchDirectory + "')`nimport " +
        $Spec.Patch.Module + "`nprint('\n'.join(" + $Spec.Patch.Module + ".apply(r'" + $scratchVendor + "')))"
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
    }

    # Stripped before the swap, so the cache tree a later rebuild links never holds a launcher
    # whose bytes name the machine that resolved it.
    $plan.Add(@{
            Kind          = 'strip-console-scripts'
            Vendor        = $scratchVendor
            SuccessPrefix = 'stripped console-script launchers:'
        })

    # Static libraries, debug symbols, C/C++ headers, bytecode caches, and package test suites
    # dominate the file count and never load at runtime; drop them before the swap and sync the
    # RECORD rows.
    $plan.Add(@{
            Kind          = 'strip-build-artifacts'
            Vendor        = $scratchVendor
            SuccessPrefix = 'stripped build artifacts:'
        })

    if ($Spec.ContainsKey('Cleanup') -and $Spec.Cleanup) {
        $plan.Add(@{
                Kind        = 'cleanup'
                VendorDir   = $scratchVendor
                RuntimeDir  = $scratchRuntime
                ExcludeDirs = @(Expand-WorkerRuntimeList -Values @($Spec.Cleanup.ExcludeDirs) -Context $expand)
                RemovePaths = @(Expand-WorkerRuntimeList -Values @($Spec.Cleanup.RemovePaths) -Context $expand)
            })
    }

    if (-not $packagesOnly) {
        # A CUDA-enabled wheel whose vendor RECORD cannot carry the toolkit DLLs (CTranslate2) gets
        # them hard-linked from the shared CUDA package tree, so the bytes stay single on disk.
        if ($Spec.ContainsKey('CudaDlls') -and $Spec.CudaDlls) {
            $plan.Add(@{
                    Kind           = 'cuda-dlls'
                    SourceDir      = Expand-WorkerRuntimeTemplate -Value $Spec.CudaDlls.SourceDir -Context $expand
                    DestinationDir = Join-Path $scratchRuntime ([string]$Spec.CudaDlls.Destination)
                    Names          = @(Expand-WorkerRuntimeList -Values @($Spec.CudaDlls.Names) -Context $expand)
                })
        }

        $extraSearchDirs = if ($Spec.ContainsKey('NativeDllSearchDirs') -and $Spec.NativeDllSearchDirs) {
            @(Expand-WorkerRuntimeList -Values @($Spec.NativeDllSearchDirs) -Context $expand)
        } else {
            @()
        }
        $plan.Add(@{
                Kind                   = 'native-dlls'
                RuntimeDir             = $scratchRuntime
                PackagesDir            = $scratchVendor
                ExtraSearchDirs        = $extraSearchDirs
                RequiredDlls           = @($Spec.NativeDlls)
                OptionalDll            = $Spec.OptionalNativeDll
                MissingDllErrorMessage = $Spec.MissingNativeDllErrorMessage
            })

        $dataFiles = if ($Spec.ContainsKey('WorkerData') -and $Spec.WorkerData) { @(Expand-WorkerRuntimeList -Values @($Spec.WorkerData) -Context $expand) } else { @() }

        $plan.Add(@{
                Kind           = 'worker-source'
                SourceDir      = Join-Path $expand['Repo'] $Spec.WorkerSource
                SharedProtocol = Join-Path $expand['Repo'] $Spec.SharedProtocol
                WorkersDir     = $scratchWorkers
                DataFiles      = $dataFiles
            })
    }

    # One swap moves the finished runtime (and its worker sources) into the cache whole; the
    # cache keeps no intermediate vendor tree.
    $plan.Add(@{
            Kind               = 'runtime-swap'
            Source             = $scratchRuntime
            Destination        = $runtimeDir
            Workers            = (-not $packagesOnly)
            WorkersSource      = $scratchWorkers
            WorkersDestination = $workersDir
        })

    return @($plan)
}
