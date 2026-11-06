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
    $scratchVendor = Join-Path $Context.ScratchVendor $Spec.Name
    $expand['ScratchVendor'] = $scratchVendor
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
                ScratchVendor   = $scratchVendor
                GuardPath       = Join-Path $vendor $Spec.GuardRelative
                ConstraintsFile = $commandConstraints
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

    # Stripped before the swap, so the cache tree a later rebuild hashes never holds a launcher
    # whose bytes name the machine that resolved it.
    $plan.Add(@{
            Kind          = 'strip-console-scripts'
            Vendor        = $scratchVendor
            SuccessPrefix = 'stripped console-script launchers:'
        })

    # The cache tree changes only by this one move, and the staged runtime goes first, so a crash
    # between the two cannot leave a bundle runtime that still names the previous tree.
    $plan.Add(@{
            Kind        = 'vendor-swap'
            Source      = $scratchVendor
            Destination = $vendor
            Invalidate  = @($runtimeDir)
        })

    $plan.Add(@{
            Kind       = 'scaffold'
            Bundle     = $expand['Bundle']
            RuntimeDir = $runtimeDir
            WorkersDir = $workersDir
            EmbedZip   = Expand-WorkerRuntimeTemplate -Value $Spec.EmbedZip -Context $expand -Pins $Pins
            PthLines   = @(Expand-WorkerRuntimeList -Values @($Spec.PthLines) -Context $expand -Pins $Pins)
            PthPath    = Join-Path $runtimeDir 'python312._pth'
        })

    $plan.Add(@{
            Kind            = 'packages'
            Source          = $vendor
            RuntimeDir      = $runtimeDir
            Destination     = Join-Path $runtimeDir 'packages'
            ExcludeDirs     = @(Expand-WorkerRuntimeList -Values @($Spec.PackageCopy.ExcludeDirs) -Context $expand -Pins $Pins)
            RemoveAfterCopy = @(Expand-WorkerRuntimeList -Values @($Spec.PackageCopy.RemoveAfterCopy) -Context $expand -Pins $Pins)
        })

    # A CUDA-enabled wheel whose vendor RECORD cannot carry the toolkit DLLs (CTranslate2) gets
    # them hard-linked from another runtime's vendor tree, so the bytes stay single on disk.
    if ($Spec.ContainsKey('CudaDlls') -and $Spec.CudaDlls) {
        $plan.Add(@{
                Kind           = 'cuda-dlls'
                SourceDir      = Expand-WorkerRuntimeTemplate -Value $Spec.CudaDlls.SourceDir -Context $expand -Pins $Pins
                DestinationDir = Join-Path $runtimeDir ([string]$Spec.CudaDlls.Destination)
                Names          = @(Expand-WorkerRuntimeList -Values @($Spec.CudaDlls.Names) -Context $expand -Pins $Pins)
            })
    }

    $plan.Add(@{
            Kind                   = 'native-dlls'
            RuntimeDir             = $runtimeDir
            PackagesDir            = Join-Path $runtimeDir 'packages'
            RequiredDlls           = @($Spec.NativeDlls)
            OptionalDll            = $Spec.OptionalNativeDll
            MissingDllErrorMessage = $Spec.MissingNativeDllErrorMessage
        })

    $dataFiles = if ($Spec.ContainsKey('WorkerData') -and $Spec.WorkerData) { @(Expand-WorkerRuntimeList -Values @($Spec.WorkerData) -Context $expand -Pins $Pins) } else { @() }

    $plan.Add(@{
            Kind           = 'worker-source'
            SourceDir      = Join-Path $expand['Repo'] $Spec.WorkerSource
            SharedProtocol = Join-Path $expand['Repo'] $Spec.SharedProtocol
            WorkersDir     = $workersDir
            DataFiles      = $dataFiles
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
