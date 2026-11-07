function Invoke-WorkerRuntimeAssembly {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] [hashtable]$Context
    )

    $plan = @(Get-WorkerRuntimePlan -Spec $Spec -Context $Context)
    $scratchVendor = Join-Path $Context.ScratchVendor $Spec.Name

    # A resolve starts from an empty tree, so a tree from an earlier resolve can never keep
    # distributions that the current pins no longer name.
    Remove-Item -LiteralPath $scratchVendor -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $scratchVendor | Out-Null

    foreach ($step in $plan) {
        switch ($step.Kind) {
            'resolve' {
                if ($step.Message) { Write-Host $step.Message }
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                if ($step.TailLines -gt 0) { Get-Content -LiteralPath $step.StdoutFile -Tail $step.TailLines | Write-Host }
            }
            'dedupe' {
                # pip --target can leave two versions of one distribution; the lexicographically last
                # dist-info RECORD is the one kept, which is the newest only when the version sorts
                # that way — recheck the keep whenever a pinned package version moves.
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
            'strip-console-scripts' {
                $dropped = Remove-VendoredConsoleScripts -PackagesRoot $step.Vendor
                Write-Host "$($step.SuccessPrefix) $dropped RECORD rows, bin tree removed"
            }
            'vendor-swap' {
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
            }
            'worker-source' {
                Copy-Item (Join-Path $step.SourceDir '*.py') $step.WorkersDir
                Copy-Item $step.SharedProtocol $step.WorkersDir
                foreach ($dataFile in @($step.DataFiles)) {
                    Copy-Item (Join-Path $step.SourceDir $dataFile) $step.WorkersDir
                }
            }
        }
    }
}
