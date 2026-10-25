<#
.SYNOPSIS
    Harness-scope helpers shared by parent and worker modes: application launch and
    configuration, fixtures, containment, and staging.
#>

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

$runtimeIsolation = @{
    'DOTNET_ROOT' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_ROOT_X86' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_MULTILEVEL_LOOKUP' = '0'
}

function Write-AppConfig {
    param([string]$AppDir, [string]$DataRoot)
    @"
{
  "schema_version": 1,
  "data_root": "$($DataRoot.Replace('\', '/'))",
  "edge": { "concurrency": 2 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }
}
"@ | Set-Content -Path (Join-Path $AppDir 'config.json') -Encoding UTF8
}

function Start-StoneText {
    param([string]$DesktopName, [string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$Arguments = '', [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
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

# ---------------- Committed EPUB fixture books. ----------------

# The smoke's books are authored once by the test fixture project
# (tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs) and committed under
# tests/fixtures/epub with a generated fixtures.json descriptor that pins each book's size and
# SHA-256. Scenario setup copies a committed book into its staging folder and verifies the pin:
# the smoke never authors an EPUB and never touches the network.
function Get-FixtureBookDirectory {
    return Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tests/fixtures/epub'
}

function Get-FixtureBookCatalog {
    # The generated descriptor: one entry per committed book, pinned by size and SHA-256.
    $catalogPath = Join-Path (Get-FixtureBookDirectory) 'fixtures.json'
    if (-not (Test-Path $catalogPath)) {
        throw "EPUB fixture catalog missing: $catalogPath (generate it with EpubFixtureGeneratorTests)."
    }
    return Get-Content $catalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Install-FixtureBook {
    # Copies one committed fixture book into a scenario staging folder and proves the copy is
    # the pinned bytes. The destination is overwritten so a stale book from an earlier run can
    # never leak into the scenario.
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$DestinationDir)
    $fixtureDir = Get-FixtureBookDirectory
    $catalogPath = Join-Path $fixtureDir 'fixtures.json'
    $catalog = Get-FixtureBookCatalog
    $entry = $catalog.books.PSObject.Properties[$Name]
    if (-not $entry) {
        throw "EPUB fixture catalog ${catalogPath} has no entry for book '$Name'."
    }
    $book = $entry.Value
    $source = Join-Path $fixtureDir $Name
    if (-not (Test-Path $source)) { throw "committed EPUB fixture book '$Name' is missing: $source" }
    New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
    $epubPath = Join-Path $DestinationDir $Name
    Copy-Item $source $epubPath -Force

    $bytes = (Get-Item $epubPath).Length
    if ($bytes -ne [long]$book.bytes) {
        throw "EPUB fixture '$Name' size mismatch at ${epubPath}: expected $($book.bytes) bytes, got $bytes."
    }
    $sha256 = Get-BuildSha256 $epubPath
    if ($sha256 -ne $book.sha256) {
        throw "EPUB fixture '$Name' SHA-256 mismatch at ${epubPath}: expected $($book.sha256), got $sha256."
    }

    $info = [ordered]@{
        title = $book.title
        provenance = $book.provenance
        chapters = $book.chapters
        words = $book.words
        epub = $epubPath
        epubBytes = $bytes
        epubSha256 = $sha256
    }
    if ($book.PSObject.Properties['excludedChapterProbe']) { $info.excludedChapterProbe = $book.excludedChapterProbe }
    if ($book.PSObject.Properties['characters']) { $info.characters = $book.characters }
    return $info
}

# ---------------- Contained-network analysis helpers. ----------------

# Mechanism: a no-capability AppContainer. Any process in the container gets a kernel token
# without network capability SIDs, so outbound socket connections fail with WSAEACCES — enforced
# by the OS network stack for that process tree, not by an environment variable, proxy, or
# firewall rule. The profile is per-user state created for the smoke and deleted afterwards.

$script:containerName = 'stonetext.smoke.netblock'

$socketProbeSource = @'
import json, os, socket, sys

mode = sys.argv[1]
results = {"mode": mode, "pid": os.getpid(), "probes": []}


def probe(name, action):
    try:
        action()
        results["probes"].append({"probe": name, "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": name,
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })


def raw_ip():
    sock = socket.socket()
    sock.settimeout(8)
    sock.connect(("8.8.8.8", 53))
    sock.close()


def by_name():
    sock = socket.create_connection(("huggingface.co", 443), timeout=8)
    sock.close()


probe("tcp-8.8.8.8:53 (raw IP, no DNS)", raw_ip)
probe("tcp-huggingface.co:443", by_name)

if mode == "in":
    # The real library request path BookNLP would take if it tried to fetch anything.
    for name in ("HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "HF_DATASETS_OFFLINE"):
        os.environ.pop(name, None)
    try:
        from huggingface_hub import hf_hub_download
        hf_hub_download("hf-internal-testing/tiny-random-bert", "config.json")
        results["probes"].append({"probe": "hf_hub_download(config.json)", "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })
    except Exception as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })

print(json.dumps(results))
'@

$versionsProbeSource = @'
import json, sys
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
    "torch_default_num_threads": torch.get_num_threads(),
}
print(json.dumps(info))
'@

# Mirrors workers/booknlp/worker.py apply_thread_policy(): env exists before torch loads,
# intra-op 4 and inter-op 1 are set before any model work.
$policyProbeSource = @'
import json, os
for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
    os.environ.setdefault(name, "4")
import torch
torch.set_num_threads(4)
torch.set_num_interop_threads(1)
info = {
    "env": {name: os.environ.get(name) for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS")},
    "parallel_info": torch.__config__.parallel_info(),
}
print(json.dumps(info))
'@

function Invoke-RuntimeProbe {
    param([string]$RuntimeDir, [string]$Script, [string]$ScriptName, [hashtable]$Environment = @{})
    $probeFile = Join-Path $smokeTemp "probe-$ScriptName-$PID.py"
    Set-Content -Path $probeFile -Value $Script -Encoding UTF8
    foreach ($key in $Environment.Keys) { Set-Item -Path "env:$key" -Value $Environment[$key] }
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $RuntimeDir 'python.exe') `
            -ArgumentList @($probeFile) -DeadlineSeconds 600 `
            -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        if ($result.ExitCode -ne 0 -or -not $result.StdOut) {
            throw "runtime probe '$ScriptName' failed (exit $($result.ExitCode)): $(Read-Log "$probeFile.err")"
        }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
        return ($lastLine | ConvertFrom-Json)
    } finally {
        foreach ($key in $Environment.Keys) { Remove-Item "env:$key" -ErrorAction SilentlyContinue }
    }
}

function Invoke-SocketProbe {
    # in: inside the no-capability AppContainer (denied). out: caller context (control).
    param([string]$AppDir, [string]$Mode)
    $runtime = Join-Path $AppDir 'runtime/booknlp'
    $probeFile = Join-Path $smokeTemp "socket-probe-$Mode-$PID.py"
    Set-Content -Path $probeFile -Value $socketProbeSource -Encoding UTF8
    $lastLine = $null
    if ($Mode -eq 'out') {
        $env:HF_HOME = Join-Path $SmokeRoot 'cache/hf-control'
        try {
            $result = Invoke-TreeProcess -FilePath (Join-Path $runtime 'python.exe') `
                -ArgumentList @($probeFile, 'out') -DeadlineSeconds 600 `
                -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        } finally {
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        if ($result.ExitCode -ne 0) { throw "socket probe out failed: $(Read-Log "$probeFile.err")" }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
    } else {
        # The containerized interpreter inherits this environment: point its HF cache inside the
        # granted smoke temp so a denial can only come from the network block, never from a
        # missing write location.
        $env:HF_HOME = Join-Path $smokeTemp "hf-in-$PID"
        New-Item -ItemType Directory -Force -Path $env:HF_HOME | Out-Null
        $handles = [StoneTextSmoke.Container]::StartInContainer(
            $script:containerName,
            (Join-Path $runtime 'python.exe'),
            "`"$probeFile`" in",
            $SmokeRoot,
            "$probeFile.out.log", "$probeFile.err.log", '')
        try {
            $exitCode = Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 120 -Optional `
                -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                -Description 'the in-container socket probe to exit'
            if ($null -eq $exitCode) {
                # Deadline expired: the owned containerized probe is terminated and reaped BEFORE
                # its handle closes, and the timeout is a named failure, never a result.
                [StoneTextSmoke.Launcher]::Kill($handles[0])
                [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
                    -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                    -Description 'the terminated in-container socket probe to be reaped')
                throw 'in-container socket probe exceeded its 120s deadline and was terminated.'
            }
            if ($exitCode -ne 0) { throw "socket probe in failed (exit $exitCode): $(Read-Log "$probeFile.err.log")" }
        } finally {
            [StoneTextSmoke.Launcher]::Close($handles[0])
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        $lines = @(Get-Content "$probeFile.out.log" -ErrorAction SilentlyContinue)
        if (-not $lines) { throw "in-container socket probe produced no output: $(Read-Log "$probeFile.err.log")" }
        $lastLine = $lines | Select-Object -Last 1
    }
    return ($lastLine | ConvertFrom-Json)
}

function Grant-ContainerAccess {
    param([string]$Sid, [string[]]$Paths)
    foreach ($path in $Paths) {
        $result = Invoke-TreeProcess -FilePath 'icacls.exe' `
            -ArgumentList @($path, '/grant', "*${Sid}:(OI)(CI)M") -DeadlineSeconds 120
        if ($result.ExitCode -ne 0) {
            $detail = (($result.StdOut, $result.StdErr) -join ' ').Trim()
            throw "icacls grant failed for ${path}: $detail"
        }
    }
}

function Start-StoneTextInContainer {
    param([string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    $handles = [StoneTextSmoke.Container]::StartInContainer(
        $script:containerName,
        (Join-Path $AppDir 'StoneText.exe'),
        '',
        $WorkingDirectory,
        (Join-Path $evidenceDir "$Tag.stdout.log"),
        (Join-Path $evidenceDir "$Tag.stderr.log"), '')
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Install-FixtureEdgeWorker {
    # Shared by the casting and conversion-recovery scenarios: the deterministic fixture
    # edge worker is staged OVER the bundle's real worker script because the app hardcodes
    # that path and has no provider override seam. The scenario's catalog is therefore the
    # deterministic fixture, never the live Edge service. Returns the per-spawn control-file
    # path: the app launches the worker with no arguments, so a file read at each one-shot
    # spawn is the minimal deterministic way to flip catalog-ok / catalog-outage mid-session.
    # -Mode selects the initial dispatcher mode; 'mixed' pairs catalog-ok with a synthesize
    # mode read from the same folder's smoke-synth-mode.txt.
    # Test infrastructure only; product code untouched.
    param([string]$AppDir, [string]$Mode = 'catalog-ok')
    $edgeWorkerDir = Join-Path $AppDir 'workers/edge'
    $fixtureWorkerSource = Join-Path $repo 'tests/fixtures/workers/edge_fixture_worker.py'
    if (-not (Test-Path $fixtureWorkerSource)) { throw "fixture worker missing: $fixtureWorkerSource" }
    Copy-Item $fixtureWorkerSource (Join-Path $edgeWorkerDir 'edge_fixture_worker.py') -Force
    @'
"""Smoke-only dispatcher over the deterministic fixture edge worker.

Staged by the casting and conversion-recovery smoke scenarios in place of the production
worker script: the application launches the worker with no arguments, so a mode control file
read at each one-shot spawn is the deterministic catalog-ok / catalog-outage / mixed switch.
"""
import os
import runpy
import sys

_here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _here)
with open(os.path.join(_here, "smoke-mode.txt"), "r", encoding="ascii") as _handle:
    _mode = _handle.read().strip() or "catalog-ok"
print("fixture edge worker dispatcher: mode %s" % _mode, file=sys.stderr, flush=True)
sys.argv = [sys.argv[0], "--mode", _mode]
runpy.run_path(os.path.join(_here, "edge_fixture_worker.py"), run_name="__main__")
'@ | Set-Content -Path (Join-Path $edgeWorkerDir 'worker.py') -Encoding Ascii
    $modeFile = Join-Path $edgeWorkerDir 'smoke-mode.txt'
    Set-Content -Path $modeFile -Value $Mode -Encoding Ascii
    return $modeFile
}

function Get-WorkerPythonPids {
    # Live python.exe processes whose command line points into the given application directory.
    param([string]$AppDir)
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    $pids = @()
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'")) {
        if ($process.CommandLine -and $process.CommandLine.ToLowerInvariant().Contains($prefix)) {
            $pids += [int]$process.ProcessId
        }
    }
    return $pids
}
