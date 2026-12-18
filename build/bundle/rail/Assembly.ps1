# Parses the version segment of a .dist-info directory name into comparable chunks: numeric
# chunks compare as integers, everything else ordinally, and shorter versions pad with zero.
function Compare-DistInfoName {
    param(
        [Parameter(Mandatory = $true)] [string]$Left,
        [Parameter(Mandatory = $true)] [string]$Right
    )

    function Get-VersionChunks {
        param([string]$Name)
        $stem = $Name -replace '\.dist-info$', ''
        $split = $stem.LastIndexOf('-')
        $version = if ($split -ge 0) { $stem.Substring($split + 1) } else { $stem }
        return , @($version -split '[.\-+_]')
    }

    $leftChunks = Get-VersionChunks -Name $Left
    $rightChunks = Get-VersionChunks -Name $Right
    $count = [Math]::Max($leftChunks.Count, $rightChunks.Count)
    for ($index = 0; $index -lt $count; $index++) {
        $leftValue = if ($index -lt $leftChunks.Count) { [string]$leftChunks[$index] } else { '0' }
        $rightValue = if ($index -lt $rightChunks.Count) { [string]$rightChunks[$index] } else { '0' }
        [long]$leftNumber = 0
        [long]$rightNumber = 0
        $leftIsNumber = [long]::TryParse($leftValue, [ref]$leftNumber)
        $rightIsNumber = [long]::TryParse($rightValue, [ref]$rightNumber)
        if ($leftIsNumber -and $rightIsNumber) {
            if ($leftNumber -lt $rightNumber) { return -1 }
            if ($leftNumber -gt $rightNumber) { return 1 }
        } elseif ($leftIsNumber -ne $rightIsNumber) {
            return $(if ($leftIsNumber) { -1 } else { 1 })
        } else {
            $comparison = [string]::CompareOrdinal($leftValue, $rightValue)
            if ($comparison -lt 0) { return -1 }
            if ($comparison -gt 0) { return 1 }
        }
    }
    return 0
}

function Invoke-WorkerRuntimeAssembly {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] [hashtable]$Context
    )

    $plan = @(Get-WorkerRuntimePlan -Spec $Spec -Context $Context)
    $stageRoot = Join-Path $Context.Temp 'runtime-stage'
    $scratchRuntime = Join-Path $stageRoot $Spec.Name
    $scratchWorkers = Join-Path (Join-Path $stageRoot 'workers') $Spec.Name

    # A staged runtime always starts from empty scratch dirs, so no file from an earlier resolve
    # can survive into the swap.
    Remove-Item -LiteralPath $scratchRuntime, $scratchWorkers -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null

    foreach ($step in $plan) {
        switch ($step.Kind) {
            'scaffold' {
                Remove-Item -LiteralPath $step.RuntimeDir -Recurse -Force -ErrorAction SilentlyContinue
                New-Item -ItemType Directory -Force -Path $step.RuntimeDir | Out-Null
                if (-not $step.PackagesOnly) {
                    # Relative ._pth: stdlib zip, local packages, and the worker tree two levels up.
                    # No "import site" line, so site is never imported; -I at launch adds the wall.
                    Expand-Archive -Force $step.EmbedZip $step.RuntimeDir
                    Set-Content -Path $step.PthPath -Value ($step.PthLines -join "`n") -Encoding ASCII
                }
            }
            'resolve' {
                if ($step.Message) { Write-Host $step.Message }
                $run = Invoke-TreeProcess -FilePath $step.Exe -ArgumentList $step.Arguments `
                    -WorkingDirectory $Context.Work -DeadlineSeconds $step.DeadlineSeconds `
                    -StdoutFile $step.StdoutFile -StderrFile $step.StderrFile
                if ($run.ExitCode -ne 0) { throw "$($step.ErrorMessage) (exit $($run.ExitCode)): $($run.StdErr)" }
                if ($step.TailLines -gt 0) { Get-Content -LiteralPath $step.StdoutFile -Tail $step.TailLines | Write-Host }
            }
            'dedupe' {
                # pip --target can leave two versions of one distribution; the newest version tuple
                # is the one kept, compared segment by segment rather than lexicographically.
                foreach ($group in @(Get-ChildItem -LiteralPath $step.VendorDir -Directory -Filter '*.dist-info' |
                            Group-Object { ($_.Name -replace '\.dist-info$', '') -replace '-[^-]+$', '' })) {
                    if ($group.Count -gt 1) {
                        $keep = $null
                        foreach ($candidate in @($group.Group)) {
                            if ($null -eq $keep -or (Compare-DistInfoName -Left $candidate.Name -Right $keep.Name) -gt 0) {
                                $keep = $candidate
                            }
                        }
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
            'strip-build-artifacts' {
                $stripped = Remove-VendoredBuildArtifacts -PackagesRoot $step.Vendor
                $megabytes = [Math]::Round($stripped.Bytes / 1MB, 1)
                Write-Host "$($step.SuccessPrefix) $($stripped.Files) files, $megabytes MB, $($stripped.Directories) directories, $($stripped.RecordRows) RECORD rows"
            }
            'cleanup' {
                foreach ($dirName in @($step.ExcludeDirs)) {
                    foreach ($directory in @(Get-ChildItem -LiteralPath $step.VendorDir -Directory -Recurse -Force -Filter $dirName -ErrorAction SilentlyContinue)) {
                        Remove-Item -LiteralPath $directory.FullName -Recurse -Force
                    }
                }
                foreach ($relative in @($step.RemovePaths)) {
                    Remove-Item -LiteralPath (Join-Path $step.RuntimeDir $relative) -Recurse -Force -ErrorAction SilentlyContinue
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
                # any vendored wheel carries it, including a shared runtime tree.
                $optional = $null
                foreach ($searchRoot in @($step.PackagesDir) + @($step.ExtraSearchDirs)) {
                    if ([string]::IsNullOrWhiteSpace([string]$searchRoot)) { continue }
                    if (-not (Test-Path -LiteralPath ([string]$searchRoot) -PathType Container)) { continue }
                    $optional = Get-ChildItem -Path ([string]$searchRoot) -Filter $step.OptionalDll -Recurse `
                        -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($optional) { break }
                }
                if ($optional -and -not (Test-Path (Join-Path $step.RuntimeDir $step.OptionalDll))) {
                    Copy-Item $optional.FullName (Join-Path $step.RuntimeDir $step.OptionalDll)
                }
            }
            'worker-source' {
                New-Item -ItemType Directory -Force -Path $step.WorkersDir | Out-Null
                Copy-Item (Join-Path $step.SourceDir '*.py') $step.WorkersDir
                Copy-Item $step.SharedProtocol $step.WorkersDir
                foreach ($dataFile in @($step.DataFiles)) {
                    Copy-Item (Join-Path $step.SourceDir $dataFile) $step.WorkersDir
                }
            }
            'runtime-swap' {
                Move-BuildVendorTree -Source $step.Source -Destination $step.Destination -Invalidate @($step.Destination)
                if ($step.Workers) {
                    Move-BuildVendorTree -Source $step.WorkersSource -Destination $step.WorkersDestination -Invalidate @($step.WorkersDestination)
                }
            }
        }
    }
}
