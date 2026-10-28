<#
.SYNOPSIS
    Provider observations for scenarios that run more than one speech provider: the staged
    runtime's own version line, the child launch plan, the scheduling class and affinity of the
    children a conversion starts, and one exported part's format facts.

.DESCRIPTION
    Every probe here reads the running system or a staged file; none of them decides whether a
    run passed. A probe returns plain data, the scenario records it as an evidence step, and the
    scenario's pure verdict judges it.
#>

# The application plans local synthesis children from the machine's physical-core topology: one
# child per core, core zero left to the UI, and each child pinned to the sibling mask of its core.
# This type reads the same processor relation the application reads, so the smoke compares an
# observed mask with the plan the application derives instead of with a restatement of the rule.
if (-not ('StoneTextSmoke.TopologyNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace StoneTextSmoke
{
    public static class TopologyNative
    {
        private const int RelationProcessorCore = 0;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint length);

        public static long[] CoreMasks()
        {
            uint length = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
            if (length == 0) { return Array.Empty<long>(); }
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
                {
                    return Array.Empty<long>();
                }
                var masks = new List<long>();
                int offset = 0;
                while (offset + 8 <= length)
                {
                    int size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0) { break; }
                    int groupCount = Marshal.ReadInt16(buffer, offset + 30);
                    int groupOffset = offset + 32;
                    for (int group = 0; group < groupCount; group++)
                    {
                        long mask = Marshal.ReadInt64(buffer, groupOffset);
                        int groupNumber = Marshal.ReadInt16(buffer, groupOffset + 8);
                        if (groupNumber == 0 && mask != 0) { masks.Add(mask); }
                        groupOffset += 16;
                    }
                    offset += size;
                }
                masks.Sort();
                return masks.ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
'@
}

function Get-SmokeSynthesisPlanMasks {
    # The affinity masks the application's launch plan hands its local synthesis children, in
    # plan order: core zero stays free (a single-core machine keeps its only core), and the
    # configured Phonon concurrency caps the width.
    param([string]$AppDir)
    $width = 1
    $configPath = Join-Path $AppDir 'config.json'
    if (Test-Path -LiteralPath $configPath) {
        $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        if ($null -ne $config.phonon -and [int]$config.phonon.concurrency -gt 0) {
            $width = [int]$config.phonon.concurrency
        }
    }
    $cores = @([StoneTextSmoke.TopologyNative]::CoreMasks())
    if ($cores.Count -eq 0) { return , @() }
    $candidates = if ($cores.Count -gt 1) { @($cores | Select-Object -Skip 1) } else { @($cores) }
    $count = [Math]::Min($width, $candidates.Count)
    $masks = @(for ($index = 0; $index -lt $count; $index++) { [long]$candidates[$index] })
    return , $masks
}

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

function Get-SmokeStagedPhononVoiceId {
    # The first English row of the staged catalogue that matches the wanted locale and gender and
    # already has its tensor on disk, in catalogue order. Reading the staged asset keeps the
    # scenario from naming a voice id of its own.
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [Parameter(Mandatory)] [string]$Locale,
        [Parameter(Mandatory)] [ValidateSet('female', 'male')] [string]$Gender,
        [string[]]$Exclude = @()
    )
    $catalogPath = Join-Path $AppDir 'runtime/phonon/voices.jsonl'
    if (-not (Test-Path -LiteralPath $catalogPath)) { throw "the staged Phonon catalogue is missing: $catalogPath" }
    foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $row = $line | ConvertFrom-Json
        if ([string]$row.language -ne 'en') { continue }
        if ([string]$row.locale -ne $Locale) { continue }
        if ([string]$row.gender -ne $Gender) { continue }
        $voiceId = [string]$row.voice_id
        if ([string]::IsNullOrEmpty($voiceId) -or [string]::IsNullOrEmpty([string]$row.filename)) { continue }
        if (@($Exclude) -contains $voiceId) { continue }
        $tensor = Join-Path (Join-Path $AppDir 'runtime/phonon') ([string]$row.filename)
        if (-not (Test-Path -LiteralPath $tensor -PathType Leaf)) { continue }
        return $voiceId
    }
    throw "the staged Phonon catalogue holds no usable English $Gender voice for locale '$Locale'."
}

function Invoke-SmokePttsVersionProbe {
    # The staged runtime proves itself: the executable line it prints is compared with the line
    # the pin records, and every catalogue row's tensor is checked for presence.
    param([Parameter(Mandatory)] [string]$AppDir, [Parameter(Mandatory)] [string]$ManifestPath)
    $runtimeDir = Join-Path $AppDir 'runtime/phonon'
    $executable = Join-Path $runtimeDir 'ptts.exe'
    $result = [ordered]@{
        executablePresent  = (Test-Path -LiteralPath $executable -PathType Leaf)
        modelFileCount     = 0
        catalogRowCount    = 0
        missingTensorCount = 0
        pinnedLine         = ''
        exitCode           = -1
        reportedLine       = ''
        error              = ''
    }
    $modelDir = Join-Path $runtimeDir 'model'
    if (Test-Path -LiteralPath $modelDir) {
        $result.modelFileCount = @(Get-ChildItem -LiteralPath $modelDir -File -Recurse).Count
    }
    $catalogPath = Join-Path $runtimeDir 'voices.jsonl'
    if (Test-Path -LiteralPath $catalogPath) {
        foreach ($line in [System.IO.File]::ReadAllLines($catalogPath, [System.Text.Encoding]::UTF8)) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $row = $line | ConvertFrom-Json
            if ([string]::IsNullOrEmpty([string]$row.voice_id)) { continue }
            $result.catalogRowCount++
            $tensor = Join-Path $runtimeDir ([string]$row.filename)
            if (-not (Test-Path -LiteralPath $tensor -PathType Leaf)) { $result.missingTensorCount++ }
        }
    }
    if (Test-Path -LiteralPath $ManifestPath) {
        $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
        $result.pinnedLine = ([string]$pin.reported_version).Trim()
    }
    if (-not $result.executablePresent) {
        $result.error = 'the staged runtime holds no ptts.exe'
        return $result
    }
    $probe = Invoke-SmokeBoundedTool -FilePath $executable -ArgumentList @('--version') -WorkingDirectory $runtimeDir -DeadlineSeconds 30
    $result.exitCode = [int]$probe.exitCode
    if ($probe.error) { $result.error = [string]$probe.error }
    $lines = @(([string]$probe.stdout) -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($lines.Count -gt 0) { $result.reportedLine = ([string]$lines[0]).Trim() }
    return $result
}

function Get-SmokeChildObservation {
    # One sample of the children an application copy owns right now. A sampled pid is recorded
    # once per run, because a short-lived child would otherwise be lost between two samples. The
    # scheduling class and the affinity are read through this process's own handles, not the
    # child's, so an inherited class cannot pass for an applied one.
    param([Parameter(Mandatory)] [string]$AppDir, [Parameter(Mandatory)] [hashtable]$Seen)
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    foreach ($process in @(Get-Process -Name 'ptts', 'ffmpeg', 'python' -ErrorAction SilentlyContinue)) {
        $pidValue = 0
        try { $pidValue = [int]$process.Id } catch { continue }
        if ($pidValue -le 0 -or $Seen.ContainsKey($pidValue)) { continue }
        $executable = ''
        try { $executable = [string]$process.Path } catch { continue }
        if ([string]::IsNullOrEmpty($executable)) { continue }
        if (-not $executable.ToLowerInvariant().StartsWith($prefix)) { continue }
        $observation = [ordered]@{
            pid           = $pidValue
            name          = [string]$process.ProcessName
            executable    = $executable
            role          = [string]$process.ProcessName
            priorityClass = ''
            affinityMask  = [long]0
        }
        if ($observation.role -eq 'python') {
            # The analysis worker keeps the normal class and no pin; only the Edge speech worker is
            # a TTS child, and its command line is what names it.
            $commandLine = ''
            try {
                $cim = Get-CimInstance Win32_Process -Filter "ProcessId = $pidValue" -ErrorAction Stop
                if ($null -ne $cim) { $commandLine = [string]$cim.CommandLine }
            } catch {
                $commandLine = ''
            }
            $observation['commandLine'] = $commandLine
            $observation.role = if ($commandLine.ToLowerInvariant().Contains('workers\edge')) { 'edge-worker' } else { 'python' }
        }
        try { $observation.priorityClass = [string]$process.PriorityClass } catch { $observation.priorityClass = '' }
        if ($observation.role -eq 'ptts') {
            try { $observation.affinityMask = $process.ProcessorAffinity.ToInt64() } catch { $observation.affinityMask = [long]0 }
        }
        $Seen[$pidValue] = $observation
    }
    return , @($Seen.Values | Sort-Object -Property pid)
}

function Get-SmokeOpusPartProbe {
    # One exported part decoded by the bundled FFprobe: format identity and measured duration, so
    # the verdict can compare it with the durations of the chunks the part was assembled from.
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
