function Read-Log {
    param([string]$Path)
    if (Test-Path $Path) {
        $content = Get-Content $Path -Raw -ErrorAction SilentlyContinue
        if ($null -eq $content) { return '' }
        return $content.Trim()
    }
    return ''
}

function Test-LockHeld {
    param([string]$DataRoot)
    try {
        $stream = [System.IO.File]::Open((Join-Path $DataRoot '.stonetext.lock'), 'Open', 'ReadWrite', 'None')
        $stream.Dispose()
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        return $true
    }
}

# The isolation the bundle must survive: a DOTNET_ROOT that does not exist plus no multilevel
# lookup. A getter, not a variable, because the caller lives in another file.
function Get-RuntimeIsolationEnvironment {
    return @{
        'DOTNET_ROOT'              = 'C:\nonexistent-stonetext-runtime'
        'DOTNET_ROOT_X86'          = 'C:\nonexistent-stonetext-runtime'
        'DOTNET_MULTILEVEL_LOOKUP' = '0'
    }
}

# One spelling for data-root comparisons: forward slashes, no trailing separator. Path
# writers normalize the separator once where they compose and interpolate the result.
function Get-DataRootKey {
    param([string]$DataRoot)
    return ([string]$DataRoot).Replace('\', '/').TrimEnd('/')
}

function Write-AppConfig {
    param([string]$AppDir, [string]$DataRoot, [string]$PhononDevice = 'cpu', [string]$LogLevel = 'error')
    $dataRootPath = Get-DataRootKey $DataRoot
    # The deterministic fixture provider returns silent MP3 frames. The production
    # silence-removal filter erases an all-silent part ("nothing was encoded"), so smoke
    # conversions disable that one export filter; every other filter still runs on the fixture.
    @"
{
  "schema_version": 8,
  "data_root": "$dataRootPath",
  "edge": { "concurrency": 2 },
  "phonon": { "device": "$PhononDevice", "cpu_threads": 4, "gpu_requests": 2 },
  "omnivoice": { "gpu_requests": 2 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "chapter_gap_ms": 5000, "silence_removal_enabled": false },
  "log": { "level": "$LogLevel" }
}
"@ | Set-Content -Path (Join-Path $AppDir 'config.json') -Encoding UTF8
}

function Start-StoneText {
    param([string]$DesktopName, [string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$Arguments = '', [string]$WorkingDirectory = '', [string]$PhononDevice = 'cpu')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot -PhononDevice $PhononDevice
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    # The harness redirects HF_HOME/HF_HUB_CACHE into its own cache root for the build tools.
    # The launched product must not inherit that: its bundled BookNLP worker selects the pinned
    # Hugging Face snapshot from the application folder through HF_HOME, and an inherited
    # HF_HUB_CACHE would override it with the (possibly empty) build cache and fail offline.
    $toolingHfHome = $env:HF_HOME
    $toolingHfHubCache = $env:HF_HUB_CACHE
    Remove-Item env:HF_HOME, env:HF_HUB_CACHE -ErrorAction SilentlyContinue
    try {
        $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
            $DesktopName,
            (Join-Path $AppDir 'StoneText.exe'),
            $Arguments,
            $WorkingDirectory,
            (Join-Path $evidenceDir "$Tag.stdout.log"),
            (Join-Path $evidenceDir "$Tag.stderr.log"))
    } finally {
        if ($null -ne $toolingHfHome) { $env:HF_HOME = $toolingHfHome }
        if ($null -ne $toolingHfHubCache) { $env:HF_HUB_CACHE = $toolingHfHubCache }
    }
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Stop-App {
    param([hashtable]$App)
    [StoneTextSmoke.Launcher]::Kill($App.Handle)
    [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
            -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
            -Description "application process $($App.Pid) to exit after kill")
    [StoneTextSmoke.Launcher]::Close($App.Handle)
}

function Wait-Exit {
    param([hashtable]$App, [int]$TimeoutSeconds)
    return Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds $TimeoutSeconds -Optional `
        -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
        -Description "application process $($App.Pid) to exit"
}
