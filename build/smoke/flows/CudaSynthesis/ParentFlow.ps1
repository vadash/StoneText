<#
.SYNOPSIS
    CudaSynthesis parent phase: this machine's GPU facts, the shared run lifecycle on the CUDA
    device mode, and the exported parts.
#>

<#
.SYNOPSIS
    Runs the CudaSynthesis parent flow and returns @{ Steps; Report }.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-CudaSynthesisPrepare returned.
#>
function Invoke-CudaSynthesisParentFlow {
    param($smoke, $fixture)
    # The GPU is queried before launch so a machine without the card, or without a driver that
    # answers nvidia-smi, fails on the step that names the missing fact. Only the first non-empty
    # line is read: one GPU is this scenario's prerequisite.
    $probe = Invoke-SmokeBoundedTool -FilePath 'nvidia-smi.exe' `
        -ArgumentList @('--query-gpu=name,driver_version,compute_cap', '--format=csv,noheader') `
        -DeadlineSeconds 30
    $gpuLine = @(([string]$probe.stdout) -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) |
        Select-Object -First 1
    $gpuFields = @()
    if ($null -ne $gpuLine) { $gpuFields = @($gpuLine -split ',' | ForEach-Object { $_.Trim() }) }
    $gpuName = if ($gpuFields.Count -ge 1) { [string]$gpuFields[0] } else { '' }
    $gpuDriverVersion = if ($gpuFields.Count -ge 2) { [string]$gpuFields[1] } else { '' }
    $gpuCapability = if ($gpuFields.Count -ge 3) { [string]$gpuFields[2] } else { '' }

    $steps = New-EvidenceStepList
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step          = 'gpu'
            exitCode      = [int]$probe.exitCode
            error         = [string]$probe.error
            name          = $gpuName
            driverVersion = $gpuDriverVersion
            capability    = $gpuCapability
        })

    # Start-StoneText rewrites config.json on every launch, so this launch runs with
    # phonon.device = cuda and the app copy stays for the parent's post-run observations.
    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'CudaSynthesis' -KeepAppDir `
        -PhononDevice 'cuda' -Steps $steps

    # The exported parts survive under the run's own data root; their names are the parent's
    # proof that the conversion reached the export. The worker records the chunk set and the
    # conversion status.
    $booksRoot = Join-Path $fixture.DataRoot 'books'
    $partFiles = @()
    if (Test-Path -LiteralPath $booksRoot) {
        $partFiles = @(Get-ChildItem -LiteralPath $booksRoot -File -Filter '*.opus' -Recurse -ErrorAction SilentlyContinue |
                Sort-Object -Property FullName)
    }
    $partFileNames = @($partFiles | ForEach-Object { [string]$_.Name })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step          = 'export'
            partFileNames = $partFileNames
            parts         = @($partFiles | ForEach-Object { [string]$_.FullName })
        })

    $reportData = $run.Report
    $reportData['gpu'] = [ordered]@{
        name          = $gpuName
        driverVersion = $gpuDriverVersion
        capability    = $gpuCapability
    }
    $reportData['analysis'] = [ordered]@{
        mechanism          = [string]$fixture.AnalysisSubstitution
        liveModelExercised = $false
    }
}
