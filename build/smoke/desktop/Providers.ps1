<#
.SYNOPSIS
    Provider observations for scenarios that run more than one speech provider: the staged
    runtime's own version line, the scheduling class and affinity of the children a conversion
    starts, and one exported part's format facts.

.DESCRIPTION
    Every probe here reads the running system or a staged file; none of them decides whether a
    run passed. A probe returns plain data, the scenario records it as an evidence step, and the
    scenario's pure verdict judges it.
#>

function Invoke-SmokeBoundedTool {
    # One child under a finite deadline; a probe that hangs is a failed probe, not a hung smoke.
    param(
        [Parameter(Mandatory)] [string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory = '',
        [int]$DeadlineSeconds = 30
    )
    $result = [ordered]@{ started = $false; exitCode = -1; stdout = ''; stderr = ''; error = '' }
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    foreach ($argument in @($ArgumentList)) { $startInfo.ArgumentList.Add([string]$argument) }
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.UseShellExecute = $false
    if ($WorkingDirectory) { $startInfo.WorkingDirectory = $WorkingDirectory }
    try {
        $probe = [System.Diagnostics.Process]::Start($startInfo)
    } catch {
        $result.error = [string]$_.Exception.Message
        return $result
    }
    $result.started = $true
    try {
        $stdoutTask = $probe.StandardOutput.ReadToEndAsync()
        $stderrTask = $probe.StandardError.ReadToEndAsync()
        if ($probe.WaitForExit($DeadlineSeconds * 1000)) {
            $result.exitCode = [int]$probe.ExitCode
            $result.stdout = [string]$stdoutTask.GetAwaiter().GetResult()
            $result.stderr = [string]$stderrTask.GetAwaiter().GetResult()
        } else {
            $probe.Kill($true)
            $result.error = "the probe exceeded its $DeadlineSeconds-second deadline"
        }
    } catch {
        $result.error = [string]$_.Exception.Message
    } finally {
        $probe.Dispose()
    }
    return $result
}

function Invoke-SmokePttsVersionProbe {
    # Each pinned component proves itself: every listed tool's first stdout line is compared
    # with the line the pin records, and every catalogue row's tensor is checked for presence in
    # the component's own staged folder. The top-level presence flag and counts cover every
    # staged component, the version lines come from the first staged component in pin order, and
    # the components array carries one evidence record per staged component.
    param([Parameter(Mandatory)] [string]$AppDir, [Parameter(Mandatory)] [string]$ManifestPath)
    $result = [ordered]@{
        executablePresent  = $false
        modelFileCount     = 0
        catalogRowCount    = 0
        missingTensorCount = 0
        pinnedLine         = ''
        exitCode           = -1
        reportedLine       = ''
        error              = ''
        components         = @()
    }
    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        $result.error = "the Phonon pin is missing: $ManifestPath"
        return $result
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    $pinComponents = @($pin.components)
    $evidence = [System.Collections.Generic.List[object]]::new()
    $exitCaptured = $false
    foreach ($component in $pinComponents) {
        $runtimeDir = Join-Path $AppDir ([string]$component.staged_path)
        if (-not (Test-Path -LiteralPath $runtimeDir -PathType Container)) { continue }
        $record = [ordered]@{
            id                 = [string]$component.id
            directory          = $runtimeDir
            executablePresent  = $true
            toolNames          = @($component.tools | ForEach-Object { [string]$_.name })
            modelFileCount     = 0
            catalogRowCount    = 0
            missingTensorCount = 0
            pinnedLine         = ([string]$component.reported_version).Trim()
            reportedLine       = ''
            error              = ''
        }
        foreach ($tool in @($component.tools)) {
            if (-not (Test-Path -LiteralPath (Join-Path $runtimeDir ([string]$tool.name)) -PathType Leaf)) {
                $record.executablePresent = $false
            }
        }
        $modelDir = Join-Path $runtimeDir ([string]$component.model.directory)
        if (Test-Path -LiteralPath $modelDir) {
            $record.modelFileCount = @(Get-ChildItem -LiteralPath $modelDir -File -Recurse).Count
        }
        $catalogPath = Join-Path $runtimeDir ([string]$component.catalog.name)
        if (Test-Path -LiteralPath $catalogPath) {
            foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $row = $line | ConvertFrom-Json
                if ([string]::IsNullOrEmpty([string]$row.voice_id)) { continue }
                $record.catalogRowCount++
                $tensor = Join-Path $runtimeDir ([string]$row.filename)
                if (-not (Test-Path -LiteralPath $tensor -PathType Leaf)) { $record.missingTensorCount++ }
            }
        }
        if (-not $record.executablePresent) {
            $record.error = "the staged component '$($record.id)' does not hold every pinned tool"
        } else {
            foreach ($tool in @($component.tools)) {
                $toolPath = Join-Path $runtimeDir ([string]$tool.name)
                $probe = Invoke-SmokeBoundedTool -FilePath $toolPath -ArgumentList @('--version') `
                    -WorkingDirectory $runtimeDir -DeadlineSeconds 30
                if (-not $exitCaptured) {
                    $result.exitCode = [int]$probe.exitCode
                    $exitCaptured = $true
                }
                $lines = @(([string]$probe.stdout) -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                $toolLine = if ($lines.Count -gt 0) { ([string]$lines[0]).Trim() } else { '' }
                if (-not $record.reportedLine) { $record.reportedLine = $toolLine }
                if ($probe.error) {
                    $record.error = [string]$probe.error
                } elseif (-not $record.error -and $toolLine -ne $record.pinnedLine) {
                    $record.error = "the staged $($tool.name) reported '$toolLine', the pin records '$($record.pinnedLine)'"
                }
            }
        }
        $evidence.Add($record)
    }
    if ($evidence.Count -eq 0) {
        $firstStagedPath = if ($pinComponents.Count -gt 0) { [string]$pinComponents[0].staged_path } else { '(none)' }
        $result.error = "no pinned Phonon component is staged under $AppDir; the pin's first staged path is '$firstStagedPath'"
        return $result
    }
    # The counts and the presence flag sum every staged component, so a tool the pin lists after
    # the first one still decides the verdict. The version lines stay the first staged
    # component's, because that is the line the pin's own version check compares, and each
    # component's failure is prefixed with its id so the joined error names the component.
    $primary = $evidence[0]
    $executablePresent = $true
    $modelFileCount = 0
    $catalogRowCount = 0
    $missingTensorCount = 0
    $errors = [System.Collections.Generic.List[string]]::new()
    foreach ($record in $evidence) {
        if (-not $record.executablePresent) { $executablePresent = $false }
        $modelFileCount += [int]$record.modelFileCount
        $catalogRowCount += [int]$record.catalogRowCount
        $missingTensorCount += [int]$record.missingTensorCount
        if (-not [string]::IsNullOrEmpty([string]$record.error)) {
            $errors.Add("component '$($record.id)': $($record.error)")
        }
    }
    $result.executablePresent = $executablePresent
    $result.modelFileCount = $modelFileCount
    $result.catalogRowCount = $catalogRowCount
    $result.missingTensorCount = $missingTensorCount
    $result.pinnedLine = [string]$primary.pinnedLine
    $result.reportedLine = [string]$primary.reportedLine
    $result.error = $errors -join '; '
    $result.components = @($evidence)
    return $result
}

function Get-SmokeChildObservation {
    # One sample of the children an application copy owns right now. A sampled pid is recorded
    # once per run, because a short-lived child would otherwise be lost between two samples. The
    # scheduling class and the affinity are read through this process's own handles, not the
    # child's, so an inherited class cannot pass for an applied one. The caller supplies the
    # pinned tool names, so every staged runtime tool is sampled as the verdict's ptts role.
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [Parameter(Mandatory)] [hashtable]$Seen,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]]$PhononToolNames
    )
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    $processNames = @($PhononToolNames) + @('ffmpeg', 'python')
    foreach ($process in @(Get-Process -Name $processNames -ErrorAction SilentlyContinue)) {
        $pidValue = 0
        try { $pidValue = [int]$process.Id } catch { continue }
        if ($pidValue -le 0 -or $Seen.ContainsKey($pidValue)) { continue }
        $executable = ''
        try { $executable = [string]$process.Path } catch { continue }
        if ([string]::IsNullOrEmpty($executable)) { continue }
        $lowerExecutable = $executable.ToLowerInvariant()
        if (-not $lowerExecutable.StartsWith($prefix)) { continue }
        $role = [string]$process.ProcessName
        if ($PhononToolNames -contains $role) { $role = 'ptts' }
        $observation = [ordered]@{
            pid           = $pidValue
            name          = [string]$process.ProcessName
            executable    = $executable
            role          = $role
            priorityClass = ''
            affinityMask  = [long]0
        }
        if ($observation.role -eq 'python') {
            # The path names the runtime the app launched: only the Edge runtime's python is a
            # speech child, and the analysis worker runs the BookNLP runtime's. The command line
            # is read as evidence and decides only when the path names neither runtime, because a
            # one-shot child can die before CIM answers.
            $commandLine = ''
            try {
                $cim = Get-CimInstance Win32_Process -Filter "ProcessId = $pidValue" -ErrorAction Stop
                if ($null -ne $cim) { $commandLine = [string]$cim.CommandLine }
            } catch {
                $commandLine = ''
            }
            $observation['commandLine'] = $commandLine
            if ($lowerExecutable.Contains('\runtime\edge\')) {
                $observation.role = 'edge-worker'
            } elseif ($lowerExecutable.Contains('\runtime\booknlp\')) {
                $observation.role = 'python'
            } else {
                $observation.role = if ($commandLine.ToLowerInvariant().Contains('\workers\edge\')) { 'edge-worker' } else { 'python' }
            }
        }
        try { $observation.priorityClass = [string]$process.PriorityClass } catch { $observation.priorityClass = '' }
        # A read that throws or comes back empty is a handle to a process that already exited,
        # not a class the child ran at, so the sample is dropped; a later poll records the child
        # if it still lives, and the verdict's per-role presence criteria keep coverage honest.
        if ([string]::IsNullOrWhiteSpace([string]$observation.priorityClass)) { continue }
        if ($observation.role -eq 'ptts') {
            try { $observation.affinityMask = $process.ProcessorAffinity.ToInt64() } catch { $observation.affinityMask = [long]0 }
        }
        $Seen[$pidValue] = $observation
    }
    return , @($Seen.Values | Sort-Object -Property pid)
}

function Get-SmokeOpusPartProbe {
    # One exported part decoded by the bundled FFprobe: probe success and measured duration, which
    # the verdict reads to prove the part decodes to non-empty audio.
    param([Parameter(Mandatory)] [string]$AppDir, [Parameter(Mandatory)] [string]$PartPath)
    $ffprobePath = Join-Path $AppDir 'runtime/ffmpeg/ffprobe.exe'
    $probe = [ordered]@{
        fileName        = [System.IO.Path]::GetFileName($PartPath)
        ffprobePresent  = (Test-Path -LiteralPath $ffprobePath -PathType Leaf)
        probeOk         = $false
        codec           = ''
        container       = ''
        channels        = 0
        sampleRate      = 0
        durationSeconds = 0.0
        error           = ''
    }
    if (-not $probe.ffprobePresent) {
        $probe.error = "the app copy holds no bundled FFprobe: $ffprobePath"
        return $probe
    }
    $result = Invoke-SmokeBoundedTool -FilePath $ffprobePath -WorkingDirectory (Split-Path -Parent $ffprobePath) `
        -ArgumentList @('-hide_banner', '-v', 'error',
        '-show_entries', 'stream=codec_name,channels,sample_rate,duration',
        '-show_entries', 'format=format_name', '-of', 'json', $PartPath) -DeadlineSeconds 60
    if ($result.error -or [int]$result.exitCode -ne 0) {
        $probe.error = if ($result.error) { [string]$result.error } else { [string]$result.stderr }
        return $probe
    }
    try {
        $document = ([string]$result.stdout) | ConvertFrom-Json
        $stream = @($document.streams)[0]
        $probe.codec = [string]$stream.codec_name
        $probe.container = [string]$document.format.format_name
        $probe.channels = [int]$stream.channels
        $probe.sampleRate = [int]$stream.sample_rate
        $probe.durationSeconds = [double]$stream.duration
        $probe.probeOk = $true
    } catch {
        $probe.error = [string]$_.Exception.Message
    }
    return $probe
}
