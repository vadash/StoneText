<#
.SYNOPSIS
    OmniVoiceSynthesis parent phase: this machine's GPU facts, the shared run lifecycle, the
    runtime's own one-chunk synthesis check, and the exported parts.
#>

<#
.SYNOPSIS
    Runs the OmniVoiceSynthesis parent flow and returns @{ Steps; Report }.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-OmniVoiceSynthesisPrepare returned.
#>
function Invoke-OmniVoiceSynthesisParentFlow {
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

    # Start-StoneText rewrites config.json on every launch, so the app copy stays for the
    # post-run observations the check below reads from it.
    $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'OmniVoiceSynthesis' -KeepAppDir -Steps $steps

    # ---- The runtime's own one-chunk check, from the app copy that just ran. ----
    $appDir = [string]$fixture.AppDir
    $catalogPath = Join-Path $appDir 'workers/omnivoice/catalog.jsonl'
    if (-not (Test-Path -LiteralPath $catalogPath)) {
        throw "the app copy has no OmniVoice catalog: $catalogPath"
    }
    $design = ''
    foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $row = $line | ConvertFrom-Json
        if (-not [string]::IsNullOrWhiteSpace([string]$row.design)) {
            $design = [string]$row.design
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($design)) {
        throw "the OmniVoice catalog names no design string: $catalogPath"
    }

    # One fixed 313-character audiobook paragraph, so two runs generate the same text and the
    # recorded duration is comparable without claiming it is the committed conversion chunk.
    $text = 'The harbor woke slowly, one lamp at a time, while the fishing boats eased out past the breakwater. ' +
    'Marta counted them from the kitchen window, as she had every morning for thirty years, ' +
    'and set the kettle on the stove before the first gull cried. ' +
    'By seven the quay was loud with nets and crates. She did not mind.'
    $textPath = Join-Path $fixture.DataRoot 'synth-check-text.txt'
    [System.IO.File]::WriteAllText($textPath, $text, (New-Object System.Text.UTF8Encoding($false)))
    $wavPath = Join-Path $fixture.DataRoot 'synth-check.wav'

    # The product clears HF_HOME and HF_HUB_CACHE for its own children, so this check does the
    # same: HF_HUB_CACHE would otherwise win over HF_HOME and point at the harness's build cache.
    # It is removed rather than set to $null, because an inherited empty value is still a set
    # cache directory.
    $savedEnvironment = @{}
    foreach ($name in @('HF_HOME', 'HF_HUB_CACHE', 'HF_HUB_OFFLINE', 'TRANSFORMERS_OFFLINE')) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    [Environment]::SetEnvironmentVariable('HF_HOME', (Join-Path $appDir 'models/huggingface'))
    Remove-Item -Path 'env:HF_HUB_CACHE' -ErrorAction SilentlyContinue
    [Environment]::SetEnvironmentVariable('HF_HUB_OFFLINE', '1')
    [Environment]::SetEnvironmentVariable('TRANSFORMERS_OFFLINE', '1')
    try {
        $check = Invoke-SmokeBoundedTool `
            -FilePath (Join-Path $appDir 'runtime/omnivoice/python.exe') `
            -ArgumentList @(
            '-B', '-I', '-X', 'utf8', (Join-Path $appDir 'workers/omnivoice/worker.py'),
            '--synth-check', '--instruct', $design, '--text-file', $textPath, '--out', $wavPath
        ) `
            -WorkingDirectory $appDir -DeadlineSeconds 300
    } finally {
        foreach ($name in $savedEnvironment.Keys) {
            $value = $savedEnvironment[$name]
            if ($null -eq $value) {
                Remove-Item -Path "env:$name" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($name, $value)
            }
        }
    }

    $checkReport = $null
    if ([int]$check.exitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace([string]$check.stdout)) {
        try { $checkReport = [string]$check.stdout | ConvertFrom-Json } catch { $checkReport = $null }
    }
    function Read-CheckField {
        param($Report, [string]$Name)
        if ($null -eq $Report) { return '' }
        return [string]$Report.$Name
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step         = 'synth-check'
            exitCode     = [int]$check.exitCode
            error        = [string]$check.error
            stderr       = ([string]$check.stderr).Trim()
            torch        = (Read-CheckField $checkReport 'torch')
            torchaudio   = (Read-CheckField $checkReport 'torchaudio')
            device       = (Read-CheckField $checkReport 'device')
            driver       = (Read-CheckField $checkReport 'driver')
            capability   = (Read-CheckField $checkReport 'capability')
            peakVramGiB  = if ($null -ne $checkReport) { [double]$checkReport.peak_vram_gib } else { 0.0 }
            audioSeconds = if ($null -ne $checkReport) { [double]$checkReport.audio_seconds } else { 0.0 }
            sampleRateHz = if ($null -ne $checkReport) { [int]$checkReport.sample_rate_hz } else { 0 }
            channels     = if ($null -ne $checkReport) { [int]$checkReport.channels } else { 0 }
            wav          = (Read-CheckField $checkReport 'wav')
            wavExists    = (Test-Path -LiteralPath $wavPath -PathType Leaf)
            measurement  = 'peak VRAM from the same runtime''s one-chunk check; not the committed conversion chunk'
        })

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
